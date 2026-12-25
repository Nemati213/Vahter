using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Vahter.Core.Processes;

namespace Vahter.Native.Tests;

/// <summary>
/// Подопытный процесс теста. Действия над процессами проверять только на нём.
/// Dispose закрывает его и его потомков, больше никого.
/// </summary>
/// <remarks>
/// Кроме потомков из <see cref="Descendants"/> у процесса есть ребёнок conhost.exe: Windows заводит его
/// для любой консольной программы.
/// </remarks>
public sealed class TestTargetProcess : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TickTimeout = TimeSpan.FromSeconds(30);

    private readonly Process _process;
    private readonly List<ProcessKey> _descendants = [];
    private readonly StringBuilder _errors = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _errorsRead = new();
    private long _lastTick;

    private TestTargetProcess(Process process)
    {
        _process = process;
    }

    public int Pid => Key.Pid;

    /// <summary>Время создания, FILETIME в UTC.</summary>
    public long CreateTime => Key.CreateTime;

    public ProcessKey Key { get; private set; }

    /// <summary>Дети, внуки и дальше. Полный список известен сразу после <see cref="Start"/>.</summary>
    public IReadOnlyList<ProcessKey> Descendants
    {
        get
        {
            lock (_descendants)
                return [.. _descendants];
        }
    }

    /// <summary>Последний счётчик от --ticks. У замороженного процесса он не растёт.</summary>
    public long LastTick => Interlocked.Read(ref _lastTick);

    public bool HasExited => _process.HasExited;

    /// <summary>Запускает Vahter.TestTarget и ждёт, пока он и всё его дерево будут готовы.</summary>
    public static TestTargetProcess Start(params string[] arguments) =>
        StartFile(Path.Combine(AppContext.BaseDirectory, "Vahter.TestTarget.exe"), arguments);

    /// <summary>То же для копии подопытного из <see cref="TargetFolder"/>.</summary>
    public static TestTargetProcess StartFile(string exePath, params string[] arguments)
    {
        var start = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        var target = new TestTargetProcess(new Process { StartInfo = start, EnableRaisingEvents = true });
        try
        {
            target.StartAndWait();
            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    /// <summary>Жив ли именно этот процесс, а не новый с тем же PID.</summary>
    public static bool IsAlive(ProcessKey key)
    {
        using var process = OpenExact(key);
        return process is { HasExited: false };
    }

    public bool WaitForExit(TimeSpan timeout) => _process.WaitForExit(timeout);

    /// <summary>Подопытный с --ticks работает: счётчик пошёл дальше.</summary>
    public bool TicksGrow()
    {
        var seen = LastTick;
        return SpinWait.SpinUntil(() => LastTick > seen + 2, TickTimeout);
    }

    /// <summary>Подопытный с --ticks стоит: счётчик не меняется.</summary>
    public bool TicksStand()
    {
        // Уже напечатанное до заморозки ещё может дочитываться из канала
        Thread.Sleep(300);
        var seen = LastTick;
        Thread.Sleep(500);
        return LastTick == seen;
    }

    public void Dispose()
    {
        // Сначала корень: после него новых потомков уже не появится
        KillAndWait(_process);
        foreach (var key in Descendants)
        {
            using var descendant = OpenExact(key);
            if (descendant is not null)
                KillAndWait(descendant);
        }

        _process.Dispose();
    }

    private void StartAndWait()
    {
        _process.OutputDataReceived += (_, e) => ReadLine(e.Data);
        _process.ErrorDataReceived += (_, e) => ReadError(e.Data);
        _process.Exited += (_, _) => _ready.TrySetException(new InvalidOperationException("Подопытный завершился раньше READY"));

        _process.Start();
        Key = new ProcessKey(_process.Id, _process.StartTime.ToFileTimeUtc());
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        try
        {
            _ready.Task.WaitAsync(StartTimeout).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException)
        {
            // Текст ошибки может прийти чуть позже, чем весть о завершении
            _errorsRead.Wait(TimeSpan.FromSeconds(3));
            lock (_errors)
                throw new InvalidOperationException($"Подопытный не запустился: {e.Message}. {_errors}", e);
        }
    }

    private void ReadLine(string? line)
    {
        var words = line?.Split(' ') ?? [];
        switch (words)
        {
            case ["READY", _]:
                _ready.TrySetResult();
                break;

            case ["TICK", var tick]:
                Interlocked.Exchange(ref _lastTick, long.Parse(tick, CultureInfo.InvariantCulture));
                break;

            case ["CHILD", var pid, var created, _]:
                var key = new ProcessKey(
                    int.Parse(pid.AsSpan("pid=".Length), CultureInfo.InvariantCulture),
                    long.Parse(created.AsSpan("created=".Length), CultureInfo.InvariantCulture));
                lock (_descendants)
                    _descendants.Add(key);
                break;
        }
    }

    private void ReadError(string? line)
    {
        if (line is null)
        {
            _errorsRead.Set();
            return;
        }

        lock (_errors)
            _errors.AppendLine(line);
    }

    private static Process? OpenExact(ProcessKey key)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(key.Pid);

            // Дескриптор открывается один раз и дальше держит PID: сверка и закрытие относятся к одному процессу
            _ = process.SafeHandle;
            if (process.StartTime.ToFileTimeUtc() == key.CreateTime)
                return process;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Процесса нет, или PID достался чужому, которого нам не открыть
        }

        process?.Dispose();
        return null;
    }

    private static void KillAndWait(Process process)
    {
        try
        {
            process.Kill();
            process.WaitForExit(ExitTimeout);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // Не запускался или уже завершается сам
        }
    }
}
