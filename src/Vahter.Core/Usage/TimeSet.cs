using Vahter.Core.History;

namespace Vahter.Core.Usage;

/// <summary>
/// Множество моментов времени: отрезки по порядку, без пересечений и стыков. Не меняется.
/// Пустые и вывернутые отрезки в него не попадают.
/// </summary>
internal sealed class TimeSet
{
    public static readonly TimeSet Empty = new([]);

    private const long QuarterTicks = 15 * TimeSpan.TicksPerMinute;

    private static readonly DateTime Start = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

    private readonly List<TimeRange> _ranges;

    private TimeSet(List<TimeRange> ranges) => _ranges = ranges;

    public IReadOnlyList<TimeRange> Ranges => _ranges;

    public TimeSpan Length => new(_ranges.Sum(x => x.Duration.Ticks));

    /// <summary>Конец последнего отрезка.</summary>
    public DateTime? End => _ranges.Count == 0 ? null : _ranges[^1].ToUtc;

    public static TimeSet Of(params IEnumerable<TimeRange> ranges)
    {
        var result = new List<TimeRange>();
        foreach (var range in ranges.Where(x => x.FromUtc < x.ToUtc).OrderBy(x => x.FromUtc))
        {
            if (result.Count == 0 || result[^1].ToUtc < range.FromUtc)
                result.Add(range);
            else if (result[^1].ToUtc < range.ToUtc)
                result[^1] = result[^1] with { ToUtc = range.ToUtc };
        }

        return result.Count == 0 ? Empty : new TimeSet(result);
    }

    public TimeSet Union(TimeSet other) => Of([.. _ranges, .. other._ranges]);

    public TimeSet Intersect(TimeSet other)
    {
        var result = new List<TimeRange>();
        for (int i = 0, j = 0; i < _ranges.Count && j < other._ranges.Count;)
        {
            var (a, b) = (_ranges[i], other._ranges[j]);
            var common = new TimeRange(a.FromUtc > b.FromUtc ? a.FromUtc : b.FromUtc, a.ToUtc < b.ToUtc ? a.ToUtc : b.ToUtc);
            if (common.FromUtc < common.ToUtc)
                result.Add(common);

            if (a.ToUtc < b.ToUtc)
                i++;
            else
                j++;
        }

        return new TimeSet(result);
    }

    public TimeSet Except(TimeSet other)
    {
        var rest = new List<TimeRange>();
        var from = Start;
        foreach (var range in other._ranges)
        {
            rest.Add(new TimeRange(from, range.FromUtc));
            from = range.ToUtc;
        }

        rest.Add(new TimeRange(from, DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc)));
        return Intersect(Of(rest));
    }

    public TimeSet Before(DateTime utc) => Intersect(Of(new TimeRange(Start, utc)));

    public TimeSet After(DateTime utc) => Except(Of(new TimeRange(Start, utc)));

    /// <summary>По кускам, каждый внутри одной четверти часа. Четверть может встретиться несколько раз.</summary>
    public IEnumerable<(DateTime QuarterUtc, TimeSpan Length)> ByQuarter()
    {
        foreach (var range in _ranges)
        {
            for (var from = range.FromUtc; from < range.ToUtc;)
            {
                var quarter = from.AddTicks(-(from.Ticks % QuarterTicks));
                var next = quarter.AddTicks(QuarterTicks);
                var to = next < range.ToUtc ? next : range.ToUtc;
                yield return (quarter, to - from);
                from = to;
            }
        }
    }
}
