using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Vahter.Core.History;
using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tree;
using Vahter.Core.Usage;
using Vahter.Storage;

namespace Vahter.Service.Recording;

/// <summary>
/// Собирает историю: нагрузку, запуск и завершение процессов, нехватку памяти и время работы программ.
/// Файл истории не открылся: ничего не собирает, но и службе работать не мешает.
/// </summary>
internal sealed class HistoryRecorder
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

    // Сеанс событий остановил кто-то другой. Открывать заново без паузы нельзя: вдруг он останавливает его каждый раз
    private static readonly TimeSpan ReopenDelay = TimeSpan.FromSeconds(5);

    private readonly HistoryStore _store;
    private readonly WindowsSources _windows;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly ProcessRegistry _registry = new();
    private readonly LoadMeter _load;
    private readonly MemoryWatch _memory;
    private readonly GapLog _gaps;

    // Готовый замер, который ждёт следующего. Трогает его только посекундный цикл, а после него остановка
    private LoadBatch? _waiting;
    private volatile UsageRecorder? _usage;
    private volatile IProcessEventSource? _events;
    private long _lostBefore;

    public HistoryRecorder(HistoryStore store, WindowsSources windows, TimeProvider time, ILogger log)
    {
        _store = store;
        _windows = windows;
        _time = time;
        _log = log;
        _load = new LoadMeter(windows.Processors, _registry.PathOf, time);
        _gaps = new GapLog(store.Writer, windows.Sleep);

        var trees = new ProcessTreeBuilder(time, windows.Processors);
        var programs = new ProgramAggregator(_registry.PathOf);
        _memory = new MemoryWatch(
            windows.Memory,
            new MemoryPressureEvaluator(time, new MemoryPressureThresholds()),
            snapshot => programs.Aggregate(trees.Build(null, snapshot)));
    }

    /// <summary>null, пока счёт не начался или истории нет.</summary>
    public UsageRecorder? Usage => _usage;

    /// <summary>Откуда события сейчас. Пока не открылись: снимки, точного источника ещё нет.</summary>
    public ProcessEventOrigin Origin => _events?.Origin ?? ProcessEventOrigin.Snapshots;

    /// <summary>Сколько событий потеряно с запуска службы, вместе с прошлыми сеансами.</summary>
    public long LostEvents => Interlocked.Read(ref _lostBefore) + (_events?.LostEvents ?? 0);

    /// <summary>Работает до отмены, потом дописывает всё, что успел узнать. Запросы к этому времени должны кончиться.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_store.State != HistoryState.Ready)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, _time, cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return;
        }

        // Без отмены: чтение короткое, а «отменено» вместо обычной остановки спрятало бы настоящую причину сбоя
        using var usage = await UsageRecorder.OpenAsync(_store.Usage, _windows.Sleep, CancellationToken.None).ConfigureAwait(false);
        if (await _store.GetRecordedUntilAsync(CancellationToken.None).ConfigureAwait(false) is { } until)
            _gaps.Add(new TimeRange(until, Now));

        // Первый отсчёт раньше событий: с него начинается счёт
        usage.Tick(Now, _windows.InterruptTime());
        _usage = usage;

        // Упал один цикл: остальные тоже останавливаем, иначе история молча стала бы неполной
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task[] loops =
        [
            Task.Run(() => WatchAsync(usage, stop.Token), CancellationToken.None),
            Task.Run(() => ListenAsync(usage, stop.Token), CancellationToken.None),
            Task.Run(() => SaveAsync(usage, stop.Token), CancellationToken.None),
        ];
        await Task.WhenAny(loops).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        finally
        {
            await FinishAsync(usage).ConfigureAwait(false);
            _usage = null;
        }
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <summary>Раз в секунду. На диск отсюда не ходим: занятый файл выглядел бы как сон.</summary>
    private async Task WatchAsync(UsageRecorder usage, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval, _time);
        do
        {
            usage.Tick(Now, _windows.InterruptTime());
            if (TryCapture() is { } snapshot)
                Observe(usage, snapshot);
        }
        while (await WaitAsync(timer, stop).ConfigureAwait(false));
    }

    private void Observe(UsageRecorder usage, ProcessSnapshot snapshot)
    {
        foreach (var exited in _registry.Check(snapshot))
            Apply(usage, exited);

        if (_load.Add(snapshot, out var pause) is { } batch)
        {
            SaveWaiting();
            _waiting = batch;
        }

        if (pause is { } range)
            _gaps.Add(range);

        // Не ждём: запись сама стоит в очереди, а этот цикл не должен сбиться
        if (_memory.Check(snapshot) is { } shortage)
            _ = _store.Writer.RecordMemoryEventAsync(shortage, CancellationToken.None);
    }

    /// <summary>
    /// Событие о запуске доходит до службы позже, чем процесс появляется в снимке. Короткий процесс попадает только
    /// в один замер, и без этой задержки его путь остался бы неизвестен навсегда.
    /// </summary>
    private void SaveWaiting()
    {
        if (_waiting is not { } batch)
            return;

        _waiting = null;
        _store.Writer.Enqueue(batch with
        {
            Items = [.. batch.Items.Select(item => item.ImagePath is null ? item with { ImagePath = _registry.PathOf(item.Key) } : item)],
        });
    }

    private async Task SaveAsync(UsageRecorder usage, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(SaveInterval, _time);
        var saved = true;
        while (await WaitAsync(timer, stop).ConfigureAwait(false))
        {
            await _gaps.SaveAsync(Now - GapLog.Lag, CancellationToken.None).ConfigureAwait(false);
            var ok = await usage.SaveAsync(Now - UsageCounter.Lag, CancellationToken.None).ConfigureAwait(false);

            // Только при смене: иначе запись в журнале Windows появлялась бы каждую минуту
            if (ok != saved)
            {
                if (ok)
                    _log.UsageSavedAgain();
                else
                    _log.UsageNotSaved();
            }

            saved = ok;
        }
    }

    private async Task ListenAsync(UsageRecorder usage, CancellationToken stop)
    {
        DateTime? deafSince = null;
        while (!stop.IsCancellationRequested)
        {
            var (source, refusal) = _windows.OpenEvents();
            await using (source.ConfigureAwait(false))
            {
                if (refusal is not null)
                    _log.EventsRefused(refusal);
                _events = source;
                if (deafSince is { } since)
                    Apply(usage, new ProcessEventsLost(Now, since));

                try
                {
                    await foreach (var processEvent in source.ReadAllAsync(stop).ConfigureAwait(false))
                        Apply(usage, processEvent);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (IOException error)
                {
                    _log.EventsStopped(error);
                }

                deafSince = Now;
                Interlocked.Add(ref _lostBefore, source.LostEvents);
                _events = null;
            }

            await Task.Delay(ReopenDelay, _time, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Apply(UsageRecorder usage, ProcessEvent processEvent)
    {
        usage.Add(processEvent);
        switch (processEvent)
        {
            case ProcessStarted started:
                _registry.Add(started);
                break;

            case ProcessExited exited:
                _registry.Remove(exited);
                _store.Writer.Enqueue(exited);
                break;

            case ProcessEventsLost lost when lost.SinceUtc < lost.AtUtc:
                _ = _store.Writer.RecordGapAsync(
                    new HistoryGap(new TimeRange(lost.SinceUtc, lost.AtUtc), GapReason.EventsLost), CancellationToken.None);
                break;
        }
    }

    private async Task FinishAsync(UsageRecorder usage)
    {
        SaveWaiting();
        if (_load.Finish() is { } batch)
            _store.Writer.Enqueue(batch);

        // Без отставания: другого случая записать эти минуты не будет
        var now = Now;
        usage.Tick(now, _windows.InterruptTime());
        await _gaps.SaveAsync(now, CancellationToken.None).ConfigureAwait(false);
        if (!await usage.SaveAsync(now, CancellationToken.None).ConfigureAwait(false))
            _log.UsageNotSaved();
    }

    private ProcessSnapshot? TryCapture()
    {
        try
        {
            return _windows.Snapshots.Capture();
        }
        catch (Exception error) when (error is Win32Exception or InvalidDataException or OutOfMemoryException)
        {
            // Следующий может получиться. Не выйдет долго: это станет пробелом
            return null;
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stop)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
