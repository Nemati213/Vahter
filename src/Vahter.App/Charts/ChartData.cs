using Vahter.Core.History;

namespace Vahter.App.Charts;

/// <summary>Отрезок с одним значением. Соседние отрезки стоят вплотную.</summary>
/// <param name="Main">Средняя загрузка в процентах, выделенная память в байтах или чтение в байтах за секунду.</param>
/// <param name="Second">Пик загрузки, память в оперативке или запись.</param>
public readonly record struct ChartStep(DateTime FromUtc, DateTime ToUtc, double Main, double Second);

/// <summary>График одного процесса, готовый к рисованию.</summary>
/// <param name="Runs">Непрерывные куски линии. Между ними данных нет.</param>
/// <param name="Gaps">Пробелы: рисуются полосой с причиной.</param>
/// <param name="Shortages">Когда не хватало памяти.</param>
/// <param name="Top">Верх шкалы.</param>
/// <param name="Zone">Часовой пояс подписей.</param>
public sealed record ChartData(
    TimeRange Range,
    LoadKind Kind,
    IReadOnlyList<IReadOnlyList<ChartStep>> Runs,
    IReadOnlyList<HistoryGap> Gaps,
    IReadOnlyList<MemoryEvent> Shortages,
    double Top,
    TimeZoneInfo Zone)
{
    /// <summary>Больше на экране не различить: линия превращается в частокол.</summary>
    internal const int MaxSteps = 360;

    public static ChartData Build(
        ProcessHistory history, LoadKind kind, TimeRange range, IReadOnlyList<MemoryEvent> shortages, TimeZoneInfo zone)
    {
        // Потеря событий замерам не мешает, линия идёт и поверх неё
        var line = new Line(range, [.. history.Gaps.Where(gap => gap.Reason != GapReason.EventsLost).Select(gap => gap.Range)]);
        foreach (var point in history.Points)
        {
            line.FillIdle(point.FromUtc, history.Step, isMemory: kind == LoadKind.Memory);

            var end = point.FromUtc + history.Step;
            var seconds = Math.Max(line.Known(point.FromUtc, end).TotalSeconds, LoadBatch.Step.TotalSeconds);
            var (main, second) = kind switch
            {
                LoadKind.Cpu => (point.CpuPercent, point.PeakCpuPercent),
                LoadKind.Memory => (point.PrivateBytes, point.WorkingSetBytes),
                _ => (point.ReadBytes / seconds, point.WriteBytes / seconds),
            };
            line.Add(point.FromUtc, end, main, second);
        }

        var runs = Merge(line.Runs, kind, range);
        var highest = runs.SelectMany(run => run).Select(step => Math.Max(step.Main, step.Second)).DefaultIfEmpty().Max();
        return new ChartData(range, kind, runs, history.Gaps, shortages, ChartScale.Top(highest, kind), zone);
    }

    public ChartStep? StepAt(DateTime utc)
    {
        foreach (var run in Runs)
        {
            if (utc < run[0].FromUtc || utc >= run[^1].ToUtc)
                continue;
            foreach (var step in run)
            {
                if (utc < step.ToUtc)
                    return step;
            }
        }

        return null;
    }

    public HistoryGap? GapAt(DateTime utc) => Gaps.FirstOrDefault(gap => utc >= gap.Range.FromUtc && utc < gap.Range.ToUtc);

    /// <summary>Самое большое значение на графике. Для процессора это пик, а не среднее.</summary>
    public ChartStep? Highest()
    {
        var steps = Runs.SelectMany(run => run);
        return Kind switch
        {
            _ when Runs.Count == 0 => null,
            LoadKind.Cpu => steps.MaxBy(step => step.Second),
            LoadKind.Memory => steps.MaxBy(step => step.Main),
            _ => steps.MaxBy(step => step.Main + step.Second),
        };
    }

    /// <summary>
    /// Соседние отрезки в один. Пик и память берутся самые большие, поэтому короткий всплеск не пропадает.
    /// Границы привязаны к часам, а не к началу графика, иначе при каждом обновлении линия чуть меняла бы форму.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<ChartStep>> Merge(
        IReadOnlyList<IReadOnlyList<ChartStep>> runs, LoadKind kind, TimeRange range)
    {
        var width = Math.Max(1, range.Duration.Ticks / MaxSteps);
        return [.. runs.Select(run => run.GroupBy(step => step.FromUtc.Ticks / width).Select(Join).ToList())];

        ChartStep Join(IEnumerable<ChartStep> group)
        {
            var steps = group.ToList();
            return new ChartStep(
                steps[0].FromUtc,
                steps[^1].ToUtc,
                kind == LoadKind.Memory ? steps.Max(step => step.Main) : Average(steps, step => step.Main),
                kind == LoadKind.Io ? Average(steps, step => step.Second) : steps.Max(step => step.Second));
        }

        static double Average(List<ChartStep> steps, Func<ChartStep, double> value) =>
            steps.Sum(step => value(step) * (step.ToUtc - step.FromUtc).Ticks) / (steps[^1].ToUtc - steps[0].FromUtc).Ticks;
    }

    /// <summary>Складывает отрезки в куски и разрывает их там, где данных нет.</summary>
    /// <param name="breaks">По порядку начала. Могут пересекаться: причины у них разные.</param>
    private sealed class Line(TimeRange range, IReadOnlyList<TimeRange> breaks)
    {
        private readonly List<List<ChartStep>> _runs = [];

        public IReadOnlyList<IReadOnlyList<ChartStep>> Runs => _runs;

        public void Add(DateTime from, DateTime to, double main, double second)
        {
            foreach (var (start, end) in Pieces(Later(from, range.FromUtc), Earlier(to, range.ToUtc)))
            {
                // Самые подробные замеры не прижаты к сетке и могут чуть заходить друг на друга
                var begin = _runs.Count > 0 ? Later(start, _runs[^1][^1].ToUtc) : start;
                if (begin >= end)
                    continue;
                if (_runs.Count == 0 || _runs[^1][^1].ToUtc != begin)
                    _runs.Add([]);
                _runs[^1].Add(new ChartStep(begin, end, main, second));
            }
        }

        /// <summary>
        /// Замера нет и пробела нет: процесс почти ничего не делал. Его загрузка была около нуля, а память прежней:
        /// служба пишет процесс, как только память меняется на мегабайт. Что стало с памятью за время пробела, неизвестно.
        /// </summary>
        /// <param name="step">Пауза короче шага это неточный таймер, а не простой: линия не должна падать до нуля.</param>
        public void FillIdle(DateTime until, TimeSpan step, bool isMemory)
        {
            if (_runs.Count == 0)
                return;

            var last = _runs[^1][^1];
            if (!isMemory && until - last.ToUtc >= step)
                Add(last.ToUtc, until, 0, 0);
            else if (Pieces(last.ToUtc, until).FirstOrDefault() is var (from, to) && from == last.ToUtc)
                Add(from, to, last.Main, last.Second);
        }

        public TimeSpan Known(DateTime from, DateTime to) =>
            Pieces(from, to).Aggregate(TimeSpan.Zero, (known, piece) => known + (piece.To - piece.From));

        private IEnumerable<(DateTime From, DateTime To)> Pieces(DateTime from, DateTime to)
        {
            foreach (var gap in breaks)
            {
                if (from >= to || gap.FromUtc >= to)
                    break;
                if (gap.ToUtc <= from)
                    continue;
                if (gap.FromUtc > from)
                    yield return (from, gap.FromUtc);
                from = gap.ToUtc;
            }

            if (from < to)
                yield return (from, to);
        }

        private static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;

        private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;
    }
}
