using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Usage;

namespace Vahter.Service.Recording;

/// <summary>Время работы программ: счётчик, его запись на диск и ответ вместе с последними минутами. Можно вызывать из разных потоков.</summary>
internal sealed class UsageRecorder : IDisposable
{
    private readonly IUsageStore _store;
    private readonly ISleepLog _sleep;
    private readonly UsageCounter _counter;

    // Прибавка между счётчиком и диском не видна ни там, ни там, поэтому чтение и запись по очереди
    private readonly SemaphoreSlim _turn = new(1, 1);
    private UsageAddition? _unsaved;

    private UsageRecorder(IUsageStore store, ISleepLog sleep, UsageCounter counter)
    {
        _store = store;
        _sleep = sleep;
        _counter = counter;
    }

    /// <exception cref="IOException">
    /// Не прочиталось, докуда досчитали. Начинать без этого нельзя: время посчиталось бы второй раз.
    /// </exception>
    public static async Task<UsageRecorder> OpenAsync(IUsageStore store, ISleepLog sleep, CancellationToken cancellationToken)
    {
        var progress = await store.GetProgressAsync(cancellationToken).ConfigureAwait(false);
        var known = sleep.Read(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));
        return new UsageRecorder(store, sleep, new UsageCounter(progress, known is [var first, ..] ? first.FromUtc : null));
    }

    /// <summary>Первый вызов нужен до событий.</summary>
    public void Tick(DateTime nowUtc, TimeSpan interruptTime) => _counter.Tick(nowUtc, interruptTime);

    public void Add(ProcessEvent processEvent) => _counter.Add(processEvent);

    public int AddFocus(IReadOnlyList<FocusInterval> intervals, int sessionId, DateTime nowUtc) =>
        _counter.AddFocus(intervals, sessionId, nowUtc);

    /// <param name="untilUtc">Обычно сейчас минус <see cref="UsageCounter.Lag"/>. Когда служба завершается: сейчас.</param>
    /// <param name="cancellationToken">Отмена.</param>
    /// <returns>false, если записать не вышло. Ничего не потеряно, следующий вызов повторит.</returns>
    public async Task<bool> SaveAsync(DateTime untilUtc, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Сначала прошлая неудача: порядок прибавок менять нельзя. Новую без неё и не берём, в счётчике ей надёжнее
            if (!await StoreAsync(cancellationToken).ConfigureAwait(false))
                return false;

            // Без журнала сна время посчиталось бы работой. Подождёт
            if (_sleep.Read(_counter.SleepSinceUtc) is not { } slept)
                return false;

            _unsaved = _counter.Take(untilUtc, slept);
            return await StoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <exception cref="IOException">История не прочиталась.</exception>
    public async Task<UsageReport> ReadAsync(TimeRange range, int limit, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Без предела: программа из последних минут может стоять в базе ниже него
            var stored = await _store.ReadAsync(range, int.MaxValue, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<UsageQuarter> recent = _sleep.Read(_counter.SleepSinceUtc) is { } slept ? _counter.Peek(slept) : [];
            return Merge(stored, [.. _unsaved?.Quarters ?? [], .. recent], range, limit);
        }
        finally
        {
            _turn.Release();
        }
    }

    public void Dispose() => _turn.Dispose();

    internal static UsageReport Merge(UsageReport stored, IReadOnlyList<UsageQuarter> recent, TimeRange range, int limit)
    {
        var rows = stored.Rows.ToDictionary(x => x.Program.Key, StringComparer.Ordinal);
        var (run, focus, away) = (stored.RunKnown, stored.FocusKnown, stored.Away);

        // Правило то же, что у базы: четверть относится к тому отрезку, где она началась
        foreach (var quarter in recent.Where(x => x.StartUtc >= range.FromUtc && x.StartUtc < range.ToUtc))
        {
            run += quarter.RunKnown;
            focus += quarter.FocusKnown;
            away += quarter.Away;
            foreach (var item in quarter.Programs)
            {
                var old = rows.GetValueOrDefault(item.Program.Key);
                rows[item.Program.Key] = new UsageRow(
                    item.Program,
                    (old?.Running ?? TimeSpan.Zero) + item.Running,
                    (old?.Active ?? TimeSpan.Zero) + item.Active,
                    old?.SeenActive == true || item.Active > TimeSpan.Zero);
            }
        }

        var sorted = rows.Values
            .OrderByDescending(x => x.Active)
            .ThenByDescending(x => x.Running)
            .ThenBy(x => x.Program.Key, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
        return new UsageReport(sorted, rows.Count - sorted.Count + stored.Omitted, run, focus, away);
    }

    private async Task<bool> StoreAsync(CancellationToken cancellationToken)
    {
        if (_unsaved is not { } addition)
            return true;

        try
        {
            await _store.AddAsync(addition.Quarters, addition.Progress, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return false;
        }

        _unsaved = null;
        return true;
    }
}
