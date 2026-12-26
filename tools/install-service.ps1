<#
Ставит службу Vahter на этот компьютер и убирает её. Windows сама спросит права администратора.
Файл хранить в UTF-8 с BOM.

  powershell -NoProfile -ExecutionPolicy Bypass -File tools\install-service.ps1
  ... -Actions Allow           разрешить службе закрывать и замораживать программы, запущенные от администратора
  ... -Actions Deny            запретить. Без ключа всё остаётся как было, а при первой установке действия запрещены
  ... -Uninstall               убрать службу и её файлы, историю оставить
  ... -Uninstall -RemoveData   убрать и историю

До установки собрать: dotnet build src/Vahter.Service -c Release

Что меняется: служба Vahter (запускается вместе с Windows), папка Program Files\Vahter и папка ProgramData\Vahter.
Больше ничего.

Что значит -Actions Allow: просить службу сможет любая программа, запущенная под вашей учётной записью, а не только Vahter.
Системные процессы, Defender и сам Vahter служба не тронет никогда, а каждое действие запишет в журнал.
#>
param(
    [switch]$Uninstall,
    [switch]$RemoveData,
    [ValidateSet('Keep', 'Allow', 'Deny')][string]$Actions = 'Keep',
    # Кому служба отвечает. Если при запросе прав введён чужой пароль, это уже другой пользователь, поэтому SID передаётся явно
    [string]$UserSid = ''
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$name = 'Vahter'
$target = Join-Path $env:ProgramFiles 'Vahter'
$data = Join-Path $env:ProgramData 'Vahter'
$exe = Join-Path $target 'Vahter.Service.exe'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Vahter.Service\bin\Release\net10.0-windows'

if ($RemoveData -and -not $Uninstall) { throw '-RemoveData работает только вместе с -Uninstall' }
if (-not $Uninstall -and -not (Test-Path -LiteralPath (Join-Path $source 'Vahter.Service.exe'))) {
    throw 'Служба не собрана: dotnet build src/Vahter.Service -c Release'
}

$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $UserSid) { $UserSid = $me.User.Value }
if ($UserSid -notmatch '^S-1-(5-21|12-1)-[0-9-]+$') { throw "«$UserSid» не учётная запись пользователя" }

# Командную строку службы читать может каждый, а менять только администратор
function Test-ActionsAllowed {
    $path = (Get-CimInstance Win32_Service -Filter "Name='$name'").PathName
    return [bool]($path -match ' --allow-actions(\s|$)')
}

if (-not $isAdmin) {
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -UserSid $UserSid -Actions $Actions"
    if ($Uninstall) { $arguments += ' -Uninstall' }
    if ($RemoveData) { $arguments += ' -RemoveData' }
    $elevated = Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    if ($elevated.ExitCode -ne 0) { Write-Output 'Не получилось, причина была в открывшемся окне'; exit 1 }

    $service = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($service) { Write-Output "Служба ${name}: $($service.Status), действия над процессами: $(if (Test-ActionsAllowed) { 'разрешены' } else { 'запрещены' })" }
    else { Write-Output "Службы $name нет" }
    exit 0
}

function Remove-VahterService {
    $service = Get-Service -Name $name -ErrorAction SilentlyContinue
    if (-not $service) { return }

    # Чужую службу с таким же именем не трогаем
    $path = (Get-CimInstance Win32_Service -Filter "Name='$name'").PathName
    if ($path -notlike "`"$exe`"*") { throw "Служба $name уже есть, но она не наша: $path" }

    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $name
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    & sc.exe delete $name | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Windows не удалила службу, код $LASTEXITCODE" }

    # Запись о службе исчезает не сразу, и новую с тем же именем создать было бы нельзя
    for ($i = 0; $i -lt 50 -and (Get-Service -Name $name -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 200 }
    if (Get-Service -Name $name -ErrorAction SilentlyContinue) {
        throw 'Служба помечена на удаление, но ещё не исчезла. Закройте окно «Службы» и повторите'
    }
}

function Remove-VahterFiles {
    if (-not (Test-Path -LiteralPath $target)) { return }
    if (-not (Test-Path -LiteralPath $exe)) { throw "В папке $target лежит что-то чужое, не трогаю" }
    Remove-Item -LiteralPath $target -Recurse -Force
}

try {
    # До удаления: потом прежнее решение узнать будет негде
    $allow = $Actions -eq 'Allow' -or ($Actions -eq 'Keep' -and (Test-ActionsAllowed))

    Remove-VahterService
    Remove-VahterFiles

    if ($Uninstall) {
        if ([Diagnostics.EventLog]::SourceExists($name)) { [Diagnostics.EventLog]::DeleteEventSource($name) }
        if ($RemoveData -and (Test-Path -LiteralPath $data)) { Remove-Item -LiteralPath $data -Recurse -Force }
        Write-Output 'Служба Vahter убрана'
        if (Test-Path -LiteralPath $data) { Write-Output "История осталась в $data" }
        exit 0
    }

    # Program Files, а не папка сборки: служба работает с правами системы, и её файлы не должен менять никто, кроме администратора
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $target -Recurse -Exclude '*.xml'

    $command = "`"$exe`" --user $UserSid"
    if ($allow) { $command += ' --allow-actions' }
    New-Service -Name $name -BinaryPathName $command -StartupType Automatic -DisplayName 'Vahter' `
        -Description 'Собирает историю нагрузки и время работы программ для приложения Vahter' | Out-Null

    # Упала: через минуту запустить снова. Флаг нужен, потому что после сбоя служба выходит сама, с кодом 1
    & sc.exe failure $name reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Не удалось задать перезапуск после сбоя, код $LASTEXITCODE" }
    & sc.exe failureflag $name 1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Не удалось задать перезапуск после сбоя, код $LASTEXITCODE" }

    Start-Service -Name $name
    Start-Sleep -Seconds 3
    $service = Get-Service -Name $name
    if ($service.Status -ne 'Running') { throw "Служба не удержалась: $($service.Status). Причина в журнале Windows «Приложение», источник Vahter" }
    Write-Output "Служба Vahter установлена и работает, действия над процессами: $(if ($allow) { 'разрешены' } else { 'запрещены' })"
    exit 0
}
catch {
    Write-Output "Ошибка: $($_.Exception.Message)"
    Read-Host 'Нажмите Enter, чтобы закрыть окно' | Out-Null
    exit 1
}
