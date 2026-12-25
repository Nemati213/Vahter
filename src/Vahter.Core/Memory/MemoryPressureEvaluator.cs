using Vahter.Core.Programs;

namespace Vahter.Core.Memory;

public sealed class MemoryPressureEvaluator : IMemoryPressureEvaluator
{
    private const int MaxCulprits = 5;

    private readonly MemoryPressureThresholds _thresholds;
    private PressureLevel _physical;
    private PressureLevel _commit;

    public MemoryPressureEvaluator()
        : this(new MemoryPressureThresholds())
    {
    }

    public MemoryPressureEvaluator(MemoryPressureThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        _thresholds = thresholds;
    }

    public MemoryPressure Evaluate(MemoryStatus status, IReadOnlyList<ProgramSummary> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);

        _physical = Next(_physical, status.AvailablePhysical, status.TotalPhysical);
        _commit = Next(_commit, status.CommitAvailable, status.CommitLimit);

        var shortage = MemoryShortage.None;
        if (_physical != PressureLevel.Normal)
            shortage |= MemoryShortage.Physical;
        if (_commit != PressureLevel.Normal)
            shortage |= MemoryShortage.Commit;

        if (shortage == MemoryShortage.None)
            return MemoryPressure.None;

        var byCommit = shortage.HasFlag(MemoryShortage.Commit);
        MemoryCulprit[] culprits = [.. programs
            .Select(p => new MemoryCulprit(p, byCommit ? p.Total.PrivateBytes : p.Total.WorkingSetBytes))
            .Where(c => c.Bytes > 0)
            .OrderByDescending(c => c.Bytes)
            .ThenBy(c => c.Program.Id, StringComparer.Ordinal)
            .Take(MaxCulprits)];

        var level = _physical > _commit ? _physical : _commit;
        return new MemoryPressure(level, shortage, culprits);
    }

    private PressureLevel Next(PressureLevel previous, long available, long total)
    {
        // Без размера судить не о чем
        if (total <= 0)
            return PressureLevel.Normal;

        var free = Math.Clamp(available, 0, total) * 100.0 / total;
        var margin = _thresholds.HysteresisPercent;

        if (free < _thresholds.CriticalPercent
            || (previous == PressureLevel.Critical && free < _thresholds.CriticalPercent + margin))
        {
            return PressureLevel.Critical;
        }

        if (free < _thresholds.LowPercent
            || (previous != PressureLevel.Normal && free < _thresholds.LowPercent + margin))
        {
            return PressureLevel.Low;
        }

        return PressureLevel.Normal;
    }
}
