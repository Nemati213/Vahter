using Vahter.Core.History;

namespace Vahter.Service.Recording;

/// <summary>
/// Время, за которое нет замеров нагрузки. Почему их нет, говорит журнал сна, а запись в нём появляется не сразу,
/// поэтому пробел сначала ждёт. Можно вызывать из разных потоков.
/// </summary>
internal sealed class GapLog(IHistoryWriter history, ISleepLog sleep)
{
    /// <summary>
    /// На столько запись отстаёт от часов. Меньше, чем у времени работы: замеры уходят на диск раз в минуту, и пробел перед
    /// ними должен успеть вместе с ними. Иначе после сбоя он выглядел бы как время, когда никто не работал.
    /// </summary>
    internal static readonly TimeSpan Lag = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly List<TimeRange> _waiting = [];

    public void Add(TimeRange range)
    {
        if (!range.IsValid)
            return;

        lock (_gate)
            _waiting.Add(range);
    }

    /// <param name="untilUtc">Обычно сейчас минус <see cref="Lag"/>. Когда служба завершается: сейчас.</param>
    /// <param name="cancellationToken">Отмена.</param>
    public async Task SaveAsync(DateTime untilUtc, CancellationToken cancellationToken)
    {
        List<TimeRange> ripe;
        lock (_gate)
            ripe = _waiting.FindAll(x => x.ToUtc <= untilUtc);
        if (ripe.Count == 0)
            return;

        // Журнал не прочитался: подождём следующей минуты
        if (sleep.Read(ripe.Min(x => x.FromUtc)) is not { } slept)
            return;

        lock (_gate)
            _waiting.RemoveAll(ripe.Contains);
        foreach (var gap in ripe.SelectMany(x => Explain(x, slept)))
            await history.RecordGapAsync(gap, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Сон внутри пробела это сон, а всё остальное время Vahter не работал.</summary>
    internal static IEnumerable<HistoryGap> Explain(TimeRange gap, IReadOnlyList<TimeRange> slept)
    {
        var from = gap.FromUtc;
        foreach (var part in slept)
        {
            var start = part.FromUtc > from ? part.FromUtc : from;
            var end = part.ToUtc < gap.ToUtc ? part.ToUtc : gap.ToUtc;
            if (start >= end)
                continue;

            if (from < start)
                yield return new HistoryGap(new TimeRange(from, start), GapReason.NotRunning);
            yield return new HistoryGap(new TimeRange(start, end), GapReason.Away);
            from = end;
        }

        if (from < gap.ToUtc)
            yield return new HistoryGap(new TimeRange(from, gap.ToUtc), GapReason.NotRunning);
    }
}
