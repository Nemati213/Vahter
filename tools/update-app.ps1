<#
Обновляет рабочий Vahter: закрывает его, собирает Release и снова открывает. Права администратора не нужны.
Файл хранить в UTF-8 с BOM.

  powershell -NoProfile -ExecutionPolicy Bypass -File tools\update-app.ps1

Запускать, когда тесты прошли. Службу скрипт не трогает, для неё есть install-service.ps1.

Закрывает так же, как установщики: через Restart Manager, то есть Vahter выходит сам и убирает значок у часов.
Принудительно не закрывает никогда. Замороженные процессы так и стоят, новый Vahter предложит их разморозить.
Если Vahter был закрыт, открывать его скрипт не станет.
#>
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'src\Vahter.App\bin\Release\net10.0-windows\Vahter.App.exe'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class PoliteExit
{
    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int Id;
        public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[] fileNames,
        uint processes, UniqueProcess[] processList, uint services, string[] serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmShutdown(uint session, uint flags, IntPtr progress);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    // Процесс узнаётся по PID и времени запуска: PID мог достаться другому. 0 значит закрылся
    public static int Ask(int id, long startTime)
    {
        uint session;
        int error = RmStartSession(out session, 0, new StringBuilder(33));
        if (error != 0) return error;
        try
        {
            var target = new UniqueProcess { Id = id };
            target.StartTime.dwLowDateTime = (int)(startTime & 0xFFFFFFFF);
            target.StartTime.dwHighDateTime = (int)(startTime >> 32);
            error = RmRegisterResources(session, 0, null, 1, new[] { target }, 0, null);
            return error != 0 ? error : RmShutdown(session, 0, IntPtr.Zero);
        }
        finally { RmEndSession(session); }
    }
}
'@

function Get-Vahter { @(Get-Process -Name 'Vahter.App' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) }

$running = Get-Vahter
foreach ($process in $running) {
    $code = [PoliteExit]::Ask($process.Id, $process.StartTime.ToFileTimeUtc())
    if ($code -ne 0 -or -not $process.WaitForExit(10000)) {
        throw "Vahter не закрылся (код $code) и работает дальше, ничего не обновлено. Закройте его сами: «Выход» у часов"
    }
    Write-Output "Закрыт прежний Vahter (PID $($process.Id))"
}

& dotnet build (Join-Path $root 'src\Vahter.App') -c Release -warnaserror -v quiet -nologo
$isBuilt = $LASTEXITCODE -eq 0

if ($running.Count -gt 0) {
    # Через проводник: иначе Vahter стал бы ребёнком этого окна и закрылся бы вместе с программой, из которой оно открыто
    & explorer.exe $exe
    $deadline = (Get-Date).AddSeconds(30)
    do { Start-Sleep -Milliseconds 300; $new = Get-Vahter } until ($new.Count -gt 0 -or (Get-Date) -gt $deadline)
    if ($new.Count -eq 0) { throw 'Vahter не открылся. Откройте его ярлыком в «Пуске»' }
    Write-Output "Открыт Vahter (PID $($new[0].Id))"
}

if (-not $isBuilt) { throw 'Сборка не удалась, работает прежняя версия' }
Write-Output "Собран из $(& git -C $root describe --always --dirty)"
