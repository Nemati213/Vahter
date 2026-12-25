using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.Core.Monitoring;

public sealed class ProcessMonitor : IProcessMonitor
{
    // Windows считает время процессора шагами около 16 мс: на коротком промежутке один шаг выглядит большой загрузкой
    private static readonly TimeSpan MinGap = TimeSpan.FromMilliseconds(500);

    private readonly IProcessSnapshotSource _snapshots;
    private readonly IMemoryStatusSource _memory;
    private readonly IProcessTreeBuilder _trees;
    private readonly IProgramAggregator _programs;
    private readonly IMemoryPressureEvaluator _pressure;
    private readonly IProcessDescriber _describer;
    private readonly TimeProvider _time;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _wake = NewSignal();
    private TimeSpan _interval;
    private Task? _loop;
    private bool _disposed;
    private int _callbackThreadId;
    private ProcessSnapshot? _previous;
    private IReadOnlyCollection<ProcessKey> _exited = [];
    private volatile MonitorFrame? _lastFrame;

    public ProcessMonitor(
        IProcessSnapshotSource snapshots,
        IMemoryStatusSource memory,
        IProcessTreeBuilder trees,
        IProgramAggregator programs,
        IMemoryPressureEvaluator pressure,
        IProcessDescriber describer,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(pressure);
        ArgumentNullException.ThrowIfNull(describer);
        ArgumentNullException.ThrowIfNull(time);

        _snapshots = snapshots;
        _memory = memory;
        _trees = trees;
        _programs = programs;
        _pressure = pressure;
        _describer = describer;
        _time = time;
    }

    public event Action<MonitorFrame>? FrameReady;

    public event Action<Exception>? CaptureFailed;

    public MonitorFrame? LastFrame => _lastFrame;

    public void Start(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);

        lock (_gate)
        {
            if (_disposed)
                return;

            _interval = interval;
            if (_loop is null)
                _loop = Task.Run(() => RunAsync(_stop.Token));
            else
                _wake.TrySetResult();
        }
    }

    public void SetInterval(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);

        lock (_gate)
        {
            _interval = interval;
            _wake.TrySetResult();
        }
    }

    public void RequestRefresh()
    {
        lock (_gate)
            _wake.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            _disposed = true;
            loop = _loop;
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        // Из обработчика ждать нельзя: цикл сам стоит на этом вызове
        if (loop is not null && Volatile.Read(ref _callbackThreadId) != Environment.CurrentManagedThreadId)
            await loop.ConfigureAwait(false);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Task wake;
            lock (_gate)
            {
                // Просьбы во время сбора и паузы склеятся в один следующий кадр
                _wake = NewSignal();
                wake = _wake.Task;
            }

            CaptureFrame(stop);
            await Task.Delay(MinGap, _time, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            TimeSpan rest;
            lock (_gate)
                rest = _interval - MinGap;
            if (rest <= TimeSpan.Zero)
                continue;

            using var delayStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var delay = Task.Delay(rest, _time, delayStop.Token);
            await Task.WhenAny(wake, delay).ConfigureAwait(false);
            await delayStop.CancelAsync().ConfigureAwait(false);
        }
    }

    private void CaptureFrame(CancellationToken stop)
    {
        MonitorFrame frame;
        try
        {
            var snapshot = _snapshots.Capture();
            var tree = _trees.Build(_previous, snapshot);
            var programs = _programs.Aggregate(tree);
            var memory = _memory.Read();
            var pressure = _pressure.Evaluate(memory, programs);
            frame = new MonitorFrame(snapshot.CapturedAtUtc, tree, programs, memory, pressure);
            ForgetExited(tree);
            _previous = snapshot;
        }
        catch (Exception error)
        {
            Notify(CaptureFailed, error, stop);
            return;
        }

        _lastFrame = frame;
        Notify(FrameReady, frame, stop);
    }

    /// <summary>Без этого кэш описаний рос бы с каждым запущенным процессом.</summary>
    private void ForgetExited(ProcessTree current)
    {
        // На кадр позже: интерфейс ещё может рисовать прошлый кадр, где эти процессы есть
        _describer.Forget(_exited);
        _exited = _previous is null
            ? []
            : [.. _previous.Processes.Select(process => process.Key).Where(key => !current.Contains(key))];
    }

    private void Notify<T>(Action<T>? handlers, T value, CancellationToken stop)
    {
        if (handlers is null)
            return;

        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            if (stop.IsCancellationRequested)
                return;

            Volatile.Write(ref _callbackThreadId, Environment.CurrentManagedThreadId);
            try
            {
                handler(value);
            }
            catch (Exception error)
            {
                // Ошибка подписчика не должна останавливать сбор
                if (value is not Exception)
                    Notify(CaptureFailed, error, stop);
            }
            finally
            {
                Volatile.Write(ref _callbackThreadId, 0);
            }
        }
    }
}
