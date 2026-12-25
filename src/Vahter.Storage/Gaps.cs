using Microsoft.Data.Sqlite;
using Vahter.Core.History;

namespace Vahter.Storage;

/// <summary>Пробелы внутри запрошенного отрезка.</summary>
internal sealed class Gaps
{
    private readonly List<HistoryGap> _all;
    private readonly List<(long From, long To)> _withoutSamples = [];
    private readonly long _start;
    private readonly long _end;

    private Gaps(List<HistoryGap> found, TimeRange range, Recorded recorded)
    {
        _all = [.. found.Where(x => x.Range.FromUtc < range.ToUtc && x.Range.ToUtc > range.FromUtc)
            .Select(x => x with { Range = Clip(x.Range, range) })];

        // До первого замера Vahter ещё не работал: это не «все процессы простаивали»
        var start = recorded.Start is { } second ? Units.FromSecond(second) : range.ToUtc;
        if (range.FromUtc < start)
            _all.Insert(0, new HistoryGap(range with { ToUtc = Earlier(start, range.ToUtc) }, GapReason.NotRunning));

        _start = recorded.Start ?? 0;
        _end = recorded.End ?? 0;

        // Потеря событий замерам не мешает: они идут из снимков
        foreach (var gap in found.Where(x => x.Reason != GapReason.EventsLost))
        {
            var from = Units.ToSecond(gap.Range.FromUtc);
            var to = Units.ToSecond(gap.Range.ToUtc);
            if (_withoutSamples.Count > 0 && from <= _withoutSamples[^1].To)
                _withoutSamples[^1] = _withoutSamples[^1] with { To = Math.Max(to, _withoutSamples[^1].To) };
            else
                _withoutSamples.Add((from, to));
        }
    }

    /// <remarks>Крайние строки грубых таблиц выходят за отрезок, и пробелы внутри них тоже нужны: по ним считается средняя загрузка.</remarks>
    public static Gaps Read(SqliteConnection connection, TimeRange range, Grid grid, Recorded recorded) => new(
        connection.List(
            "SELECT t_from, t_to, reason FROM gap WHERE t_to > $from AND t_from < $to ORDER BY t_from, id",
            static row => new HistoryGap(
                new TimeRange(DateTime.FromFileTimeUtc(row.GetInt64(0)), DateTime.FromFileTimeUtc(row.GetInt64(1))),
                Enum.Parse<GapReason>(row.GetString(2))),
            CancellationToken.None,
            ("$from", Units.FromSecond(grid.From).ToFileTimeUtc()),
            ("$to", Units.FromSecond(grid.To + grid.Step).ToFileTimeUtc())),
        range,
        recorded);

    /// <summary>
    /// Для показа: соседние с одной причиной слиты, а те, что короче шага, выброшены. Иначе их слишком много:
    /// Modern Standby засыпает и просыпается сотни раз в день.
    /// </summary>
    public IReadOnlyList<HistoryGap> Visible(long step)
    {
        var width = TimeSpan.FromSeconds(step);
        var merged = new List<HistoryGap>();
        foreach (var reason in _all.GroupBy(x => x.Reason))
        {
            var start = merged.Count;
            foreach (var gap in reason)
            {
                if (merged.Count > start && gap.Range.FromUtc - merged[^1].Range.ToUtc < width)
                {
                    var range = merged[^1].Range;
                    merged[^1] = gap with { Range = range with { ToUtc = Later(range.ToUtc, gap.Range.ToUtc) } };
                }
                else
                {
                    merged.Add(gap);
                }
            }
        }

        return [.. merged.Where(x => x.Range.Duration >= width).OrderBy(x => x.Range.FromUtc)];
    }

    /// <summary>Сколько секунд между этими двумя замеры действительно шли.</summary>
    public long KnownSeconds(long from, long to)
    {
        from = Math.Max(from, _start);
        to = Math.Min(to, _end);
        var known = to - from;
        foreach (var gap in _withoutSamples)
            known -= Math.Max(0, Math.Min(to, gap.To) - Math.Max(from, gap.From));
        return known;
    }

    private static TimeRange Clip(TimeRange gap, TimeRange range) =>
        new(Later(gap.FromUtc, range.FromUtc), Earlier(gap.ToUtc, range.ToUtc));

    private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
}
