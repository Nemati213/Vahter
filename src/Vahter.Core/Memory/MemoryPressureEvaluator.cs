using Vahter.Core.Programs;
using Vahter.Core.Protection;

namespace Vahter.Core.Memory;

public sealed class MemoryPressureEvaluator : IMemoryPressureEvaluator
{
    private const int MaxCulprits = 5;

    private readonly TimeProvider _time;
    private readonly MemoryPressureThresholds _thresholds;
    private PressureLevel _physical;
    private PressureLevel _commit;
    private PressureLevel _shownCommit;
    private long _commitShortSince;

    public MemoryPressureEvaluator()
        : this(TimeProvider.System, new MemoryPressureThresholds())
    {
    }

    public MemoryPressureEvaluator(TimeProvider time, MemoryPressureThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(thresholds);
        _time = time;
        _thresholds = thresholds;
    }

    public MemoryPressure Evaluate(MemoryStatus status, IReadOnlyList<ProgramSummary> programs)
    {
        ArgumentNullException.ThrowIfNull(programs);

        _physical = Next(_physical, status.AvailablePhysical, status.TotalPhysical, _thresholds.Physical);
        var previous = _commit;
        _commit = Next(previous, status.CommitAvailable, status.CommitLimit, _thresholds.Commit);
        if (previous == PressureLevel.Normal)
            _commitShortSince = _time.GetTimestamp();

        // Уже показанное не прячем: ждать надо только перед первым показом
        if (_commit != PressureLevel.Low
            || _shownCommit != PressureLevel.Normal
            || _time.GetElapsedTime(_commitShortSince) >= _thresholds.CommitLowDelay)
        {
            _shownCommit = _commit;
        }

        var pressure = new MemoryPressure(_physical, _shownCommit, []);
        return pressure.Main == MemoryShortage.None
            ? MemoryPressure.None
            : pressure with { Culprits = FindCulprits(programs, pressure.Main) };
    }

    private static MemoryCulprit[] FindCulprits(IReadOnlyList<ProgramSummary> programs, MemoryShortage shortage) =>
        [.. programs
            .Where(p => !IsKernel(p.ImageName))
            .Select(p => new MemoryCulprit(p, shortage == MemoryShortage.Commit ? p.Total.PrivateBytes : p.Total.WorkingSetBytes))
            .Where(c => c.Bytes > 0)
            .OrderByDescending(c => c.Bytes)
            .ThenBy(c => c.Program.Id, StringComparer.Ordinal)
            .Take(MaxCulprits)];

    /// <summary>Memory Compression, Registry, Secure System: это части ядра, и закрыть их нельзя.</summary>
    private static bool IsKernel(string imageName) => SystemProcesses.Find(imageName) is { Role: SystemRole.Kernel };

    private PressureLevel Next(PressureLevel previous, long available, long total, MemoryLimits limits)
    {
        // Без размера судить не о чем
        if (total <= 0)
            return PressureLevel.Normal;

        var free = Math.Clamp(available, 0, total);
        var low = limits.Low.For(total);
        var critical = limits.Critical.For(total);
        var margin = low * _thresholds.Hysteresis;

        if (free < critical || (previous == PressureLevel.Critical && free < critical + margin))
            return PressureLevel.Critical;

        if (free < low || (previous != PressureLevel.Normal && free < low + margin))
            return PressureLevel.Low;

        return PressureLevel.Normal;
    }
}
