<#
Замер условия этапа 1: доля процессора и память ОДНОГО запущенного этим скриптом процесса.
Windows PowerShell 5.1, права администратора не нужны. Файл хранить в UTF-8 с BOM.

  powershell -NoProfile -ExecutionPolicy Bypass -File measure.ps1 -ExePath <...>\Vahter.App.exe
  ... -Seconds 120 -WarmupSeconds 60 -Minimized -JsonPath result.json

Коды выхода:
  0  условие выполнено        1  порог превышен
  2  замер недействителен или ничего не доказывает (вышел раньше, сон, мало процессов, машина занята)
  3  процесс не закрылся по CloseMainWindow и оставлен работать (PID напечатан)
#>
param(
    [Parameter(Mandatory)][string]$ExePath,
    [string]$Arguments = '',
    [ValidateRange(0, 3600)][int]$WarmupSeconds = 60,
    [ValidateRange(2, 86400)][int]$Seconds = 60,
    [ValidateRange(200, 60000)][int]$IntervalMs = 1000,
    [double]$MaxCpuPercent = 1.0,
    [double]$MaxMemoryMB = 200,
    [int]$MinProcesses = 450,
    [int]$MaxSystemLoad = 80,
    [int]$WindowTimeoutSeconds = 30,
    [int]$CloseTimeoutSeconds = 20,
    [switch]$Minimized,
    [switch]$KillIfStuck,
    [string]$JsonPath = ''
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$exe = (Resolve-Path -LiteralPath $ExePath).ProviderPath
if ([IO.Path]::GetExtension($exe) -ne '.exe') { throw "Нужен путь к .exe, а не $exe" }

# TotalProcessorTime копится тиками таймера, такты точнее: это перекрёстная проверка.
$cycles = $false
try {
    Add-Type -Namespace VahterMeasure -Name Native -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);
[DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
[DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
[DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
[DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr window, int command);
[DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
[DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);

public static bool IsScreenLocked()
{
    IntPtr desktop = OpenInputDesktop(0, false, 0x0100);
    if (desktop == IntPtr.Zero) return true;
    CloseDesktop(desktop);
    return false;
}

public static double CyclesPerSecond()
{
    double best = 0;
    for (int i = 0; i < 10; i++)
    {
        ulong before, after;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        QueryThreadCycleTime(GetCurrentThread(), out before);
        while (watch.ElapsedMilliseconds < 20) { }
        QueryThreadCycleTime(GetCurrentThread(), out after);
        best = Math.Max(best, (after - before) / watch.Elapsed.TotalSeconds);
    }
    return best;
}
'@
    $cyclesPerSecond = [VahterMeasure.Native]::CyclesPerSecond()
    $cycles = $cyclesPerSecond -gt 0
}
catch { Write-Output "Перекрёстная проверка по тактам недоступна: $($_.Exception.Message)" }

# Всего ядер в машине, а не доступных этому окну PowerShell.
$cores = [int](Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors

function Get-ProcessTotal {
    $all = [Diagnostics.Process]::GetProcesses()
    $count = $all.Length
    foreach ($item in $all) { $item.Dispose() }
    $count
}

$samples = New-Object System.Collections.Generic.List[object]
$counts = New-Object System.Collections.Generic.List[int]
$problems = New-Object System.Collections.Generic.List[string]
$doubts = New-Object System.Collections.Generic.List[string]   # занижают расход: удачный замер не засчитывается
$result = $null
$stuck = $false
$process = $null

$start = New-Object Diagnostics.ProcessStartInfo $exe, $Arguments
$start.UseShellExecute = $true     # иначе приложение унаследует наш вывод и вызывающий зависнет
$start.WorkingDirectory = Split-Path $exe

try {
    $process = [Diagnostics.Process]::Start($start)
    if ($null -eq $process) { throw 'Windows не вернула запущенный процесс' }
    # Открытый дескриптор не даёт Windows отдать этот PID другому процессу.
    $null = $process.Handle
    $id = $process.Id
    $startedAt = $process.StartTime
    try { $image = $process.MainModule.FileName } catch { $image = $null }
    if ($image -and $image -ne $exe) { $problems.Add("запустился другой файл: $image") }
    Write-Output ("Запущен {0}, PID {1}, создан {2:HH:mm:ss.fff}. Прогрев {3} с, замер {4} с." -f (Split-Path $exe -Leaf), $id, $startedAt, $WarmupSeconds, $Seconds)

    # Прогрев считается от появления окна: на загруженной машине старт занимает секунды.
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    while ($deadline.Elapsed.TotalSeconds -lt $WindowTimeoutSeconds -and -not $process.HasExited) {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    }
    $deadline.Restart()
    $wasMinimized = $false
    while ($deadline.Elapsed.TotalSeconds -lt $WarmupSeconds -and -not $process.HasExited) {
        Start-Sleep -Milliseconds 250
        if ($Minimized -and -not $wasMinimized -and $cycles) {
            $process.Refresh()
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
                $null = [VahterMeasure.Native]::ShowWindowAsync($process.MainWindowHandle, 6)
                $wasMinimized = $true
            }
        }
    }
    if ($process.HasExited) { throw "процесс вышел во время прогрева, код $($process.ExitCode)" }
    if ($Minimized -and -not $wasMinimized) { $doubts.Add('окно не удалось свернуть') }

    $process.Refresh()
    $hasWindow = $process.MainWindowHandle -ne [IntPtr]::Zero
    $locked = $cycles -and [VahterMeasure.Native]::IsScreenLocked()
    $counts.Add((Get-ProcessTotal))

    [uint64]$cycleFirst = 0; [uint64]$cycleLast = 0
    [long]$idle0 = 0; [long]$kernel0 = 0; [long]$user0 = 0; [long]$idle1 = 0; [long]$kernel1 = 0; [long]$user1 = 0
    if ($cycles) { $null = [VahterMeasure.Native]::GetSystemTimes([ref]$idle0, [ref]$kernel0, [ref]$user0) }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $cpuFirst = $process.TotalProcessorTime.TotalSeconds
    if ($cycles) { $null = [VahterMeasure.Native]::QueryProcessCycleTime($process.Handle, [ref]$cycleFirst) }
    $timeLast = $watch.Elapsed.TotalSeconds
    $timeFirst = $timeLast
    $cpuLast = $cpuFirst

    $total = [int][Math]::Ceiling($Seconds * 1000 / $IntervalMs)
    for ($index = 1; $index -le $total; $index++) {
        $wait = [int]($index * $IntervalMs - $watch.Elapsed.TotalMilliseconds)
        if ($wait -gt 0) { Start-Sleep -Milliseconds $wait }
        if ($process.HasExited) { throw "процесс вышел во время замера, код $($process.ExitCode)" }

        # Время и процессор читаются рядом, тяжёлый Refresh идёт после них.
        $now = $watch.Elapsed.TotalSeconds
        $cpu = $process.TotalProcessorTime.TotalSeconds
        if ($cycles) { $null = [VahterMeasure.Native]::QueryProcessCycleTime($process.Handle, [ref]$cycleLast) }
        $process.Refresh()
        $span = $now - $timeLast
        $samples.Add([pscustomobject]@{
                Span    = $span
                Cpu     = 100 * ($cpu - $cpuLast) / ($span * $cores)
                Private = $process.PrivateMemorySize64 / 1MB
                Working = $process.WorkingSet64 / 1MB
                Handles = $process.HandleCount
            })
        $timeLast = $now
        $cpuLast = $cpu
        if ($index % 10 -eq 0) { $counts.Add((Get-ProcessTotal)) }
    }
    $counts.Add((Get-ProcessTotal))

    $load = $null
    if ($cycles) {
        $null = [VahterMeasure.Native]::GetSystemTimes([ref]$idle1, [ref]$kernel1, [ref]$user1)
        # Время ядра уже включает простой.
        $all = ($kernel1 - $kernel0) + ($user1 - $user0)
        if ($all -gt 0) { $load = [Math]::Round(100 * (1 - ($idle1 - $idle0) / $all), 0) }
        if ($load -gt $MaxSystemLoad) { $doubts.Add("вся машина занята на $load%: процессу не хватало ядер, расход занижен") }
    }
    if ($locked) { $doubts.Add('экран заблокирован: отрисовка могла не идти') }
    $longest = ($samples | Measure-Object Span -Maximum).Maximum
    if ($longest * 1000 -gt 3 * $IntervalMs + 2000) { $problems.Add(('разрыв между отсчётами {0:N1} с: компьютер спал или завис' -f $longest)) }
    # conhost есть у любой консольной программы и к её расходу не относится.
    $conhost = Join-Path $env:SystemRoot 'System32\conhost.exe'
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $id" |
            Where-Object { $_.CreationDate -ge $startedAt -and $_.ExecutablePath -ne $conhost })
    if ($children.Count) { $doubts.Add("есть дочерние процессы ($($children.Count)), их расход в замер не вошёл") }

    $elapsed = $timeLast - $timeFirst
    $cpuStat = $samples | Measure-Object Cpu -Maximum
    $privateStat = $samples | Measure-Object Private -Maximum -Average
    $workingStat = $samples | Measure-Object Working -Maximum -Average
    $countStat = $counts | Measure-Object -Minimum -Maximum
    if ($countStat.Minimum -lt $MinProcesses) { $doubts.Add("процессов было $($countStat.Minimum), а условие требует $MinProcesses") }
    $third = [Math]::Max(1, [int]($samples.Count / 3))
    $growth = ($samples | Select-Object -Last $third | Measure-Object Private -Average).Average -
              ($samples | Select-Object -First $third | Measure-Object Private -Average).Average

    $result = [ordered]@{
        File             = Split-Path $exe -Leaf
        Seconds          = [Math]::Round($elapsed, 1)
        Samples          = $samples.Count
        LogicalCores     = $cores
        ProcessesMin     = $countStat.Minimum
        ProcessesMax     = $countStat.Maximum
        CpuAverage       = [Math]::Round(100 * ($cpuLast - $cpuFirst) / ($elapsed * $cores), 3)
        CpuMaxInterval   = [Math]::Round($cpuStat.Maximum, 3)
        CpuByCycles      = $(if ($cycles) { [Math]::Round(100 * ($cycleLast - $cycleFirst) / $cyclesPerSecond / ($elapsed * $cores), 3) } else { $null })
        PrivateAverageMB = [Math]::Round($privateStat.Average, 1)
        PrivateMaxMB     = [Math]::Round($privateStat.Maximum, 1)
        PrivatePeakMB    = [Math]::Round($process.PeakPagedMemorySize64 / 1MB, 1)
        PrivateGrowthMB  = [Math]::Round($growth, 1)
        WorkingAverageMB = [Math]::Round($workingStat.Average, 1)
        WorkingMaxMB     = [Math]::Round($workingStat.Maximum, 1)
        WorkingPeakMB    = [Math]::Round($process.PeakWorkingSet64 / 1MB, 1)
        HandlesFirst     = $samples[0].Handles
        HandlesLast      = $samples[$samples.Count - 1].Handles
        Window           = $(if (-not $hasWindow) { 'none' } elseif ($wasMinimized) { 'minimized' } else { 'visible' })
        ScreenLocked     = $locked
        SystemLoad       = $load
        FreeMemoryMB     = [int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1KB)
    }
}
catch { $problems.Add($_.Exception.Message) }
finally {
    if ($null -ne $process -and -not $process.HasExited) {
        $process.Refresh()
        $asked = $process.CloseMainWindow()
        if (-not $asked) { Write-Output 'Главного окна нет, CloseMainWindow послать некуда.' }
        if (-not $process.WaitForExit($CloseTimeoutSeconds * 1000)) {
            if ($KillIfStuck) {
                $process.Kill()    # по удерживаемому дескриптору, а не по имени или PID
                $null = $process.WaitForExit(5000)
                Write-Output "Процесс $id не закрылся сам и завершён принудительно (-KillIfStuck)."
            }
            else {
                $stuck = $true
                Write-Output "ВНИМАНИЕ: процесс $id (создан $($startedAt.ToString('o'))) не закрылся за $CloseTimeoutSeconds с и оставлен работать."
            }
        }
    }
    if ($null -ne $process -and $process.HasExited) { Write-Output "Процесс $id завершён, код $($process.ExitCode)." }
}

if ($null -ne $result) {
    $r = $result
    $rows = @(
        [pscustomobject]@{ Показатель = 'Процессор, % всей машины'; Среднее = '{0:N2}' -f $r.CpuAverage; Максимум = '{0:N2}' -f $r.CpuMaxInterval; Порог = "< $MaxCpuPercent (среднее)" }
        [pscustomobject]@{ Показатель = 'То же по тактам (проверка)'; Среднее = $(if ($null -ne $r.CpuByCycles) { '{0:N2}' -f $r.CpuByCycles } else { 'нет' }); Максимум = ''; Порог = '' }
        [pscustomobject]@{ Показатель = 'Private bytes, МБ'; Среднее = '{0:N1}' -f $r.PrivateAverageMB; Максимум = '{0:N1}' -f $r.PrivateMaxMB; Порог = "< $MaxMemoryMB (максимум)" }
        [pscustomobject]@{ Показатель = 'Working set, МБ'; Среднее = '{0:N1}' -f $r.WorkingAverageMB; Максимум = '{0:N1}' -f $r.WorkingMaxMB; Порог = "< $MaxMemoryMB (максимум)" }
    )
    Write-Output ($rows | Format-Table -AutoSize | Out-String -Width 160).Trim()
    Write-Output ''
    Write-Output ("Отсчётов {0} за {1:N1} с, логических ядер {2}, процессов в системе {3}-{4}." -f $r.Samples, $r.Seconds, $r.LogicalCores, $r.ProcessesMin, $r.ProcessesMax)
    Write-Output ("Пик за всю жизнь процесса: private {0:N1} МБ, working set {1:N1} МБ. Рост private за замер {2:N1} МБ, дескрипторы {3} -> {4}." -f $r.PrivatePeakMB, $r.WorkingPeakMB, $r.PrivateGrowthMB, $r.HandlesFirst, $r.HandlesLast)
    Write-Output ("Окно: {0}. Экран заблокирован: {1}. Загрузка машины {2}%. Свободно оперативки {3} МБ." -f $r.Window, $r.ScreenLocked, $r.SystemLoad, $r.FreeMemoryMB)
}

# Из двух оценок процессора берётся худшая.
$passed = $null -ne $result -and [Math]::Max($result.CpuAverage, [double]$result.CpuByCycles) -lt $MaxCpuPercent -and
          $result.PrivateMaxMB -lt $MaxMemoryMB -and $result.WorkingMaxMB -lt $MaxMemoryMB
$code = if ($stuck) { 3 } elseif ($problems.Count) { 2 } elseif (-not $passed) { 1 } elseif ($doubts.Count) { 2 } else { 0 }
foreach ($problem in $problems) { Write-Output "Замер недействителен: $problem" }
foreach ($doubt in $doubts) { Write-Output "Сомнение: $doubt" }
Write-Output ("ИТОГ: {0}" -f @('условие выполнено', 'ПОРОГ ПРЕВЫШЕН', 'замер недействителен', 'процесс остался работать')[$code])

if ($JsonPath -and $null -ne $result) {
    $result['ExitCode'] = $code
    $result['Problems'] = @($problems) + @($doubts)
    # Полный путь не пишется: репозиторий публичный.
    $result | ConvertTo-Json | Out-File -LiteralPath $JsonPath -Encoding utf8
}
if ($null -ne $process) { $process.Dispose() }
exit $code
