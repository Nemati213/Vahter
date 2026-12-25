using Vahter.Core.History;

namespace Vahter.Core.Usage;

/// <summary>Раскладывает время по четвертям часа и программам.</summary>
internal sealed class QuarterTable
{
    private readonly SortedDictionary<DateTime, Quarter> _quarters = [];

    public void AddRunKnown(TimeSet time) => Add(time, static (quarter, length) => quarter.RunKnown += length);

    public void AddFocusKnown(TimeSet time) => Add(time, static (quarter, length) => quarter.FocusKnown += length);

    public void AddAway(TimeSet time) => Add(time, static (quarter, length) => quarter.Away += length);

    public void AddRunning(UsageProgram program, TimeSet time) => Add(time, (quarter, length) =>
    {
        var row = quarter.Of(program);
        quarter.Programs[program.Key] = row with { Running = row.Running + length };
    });

    public void AddActive(UsageProgram program, TimeSet time) => Add(time, (quarter, length) =>
    {
        var row = quarter.Of(program);
        quarter.Programs[program.Key] = row with { Active = row.Active + length };
    });

    public IReadOnlyList<UsageQuarter> ToList() =>
        [.. _quarters.Select(x => new UsageQuarter(x.Key, [.. x.Value.Programs.Values], x.Value.RunKnown, x.Value.FocusKnown, x.Value.Away))];

    private void Add(TimeSet time, Action<Quarter, TimeSpan> add)
    {
        foreach (var (start, length) in time.ByQuarter())
        {
            if (!_quarters.TryGetValue(start, out var quarter))
                _quarters.Add(start, quarter = new Quarter());
            add(quarter, length);
        }
    }

    private sealed class Quarter
    {
        public SortedDictionary<string, ProgramTime> Programs { get; } = new(StringComparer.Ordinal);

        public TimeSpan RunKnown { get; set; }

        public TimeSpan FocusKnown { get; set; }

        public TimeSpan Away { get; set; }

        public ProgramTime Of(UsageProgram program) => Programs.GetValueOrDefault(program.Key) ?? new ProgramTime(program, default, default);
    }
}
