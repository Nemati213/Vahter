using Vahter.Core.History;
using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Native;
using Vahter.Native.Events;
using Vahter.Native.Power;

namespace Vahter.Service.Recording;

/// <summary>Всё, что служба спрашивает у Windows. Тесты подставляют своё.</summary>
internal sealed record WindowsSources : IDisposable
{
    private readonly List<IDisposable> _owned = [];

    /// <summary>Снимки для нагрузки.</summary>
    public required IProcessSnapshotSource Snapshots { get; init; }

    /// <summary>Открывает события заново. Второе значение: почему вместо событий Windows достались снимки.</summary>
    public required Func<(IProcessEventSource Source, Exception? Refusal)> OpenEvents { get; init; }

    public required ISleepLog Sleep { get; init; }

    public required IMemoryStatusSource Memory { get; init; }

    /// <summary>Время, которое идёт и во сне.</summary>
    public required Func<TimeSpan> InterruptTime { get; init; }

    public required int Processors { get; init; }

    public static WindowsSources Open(TimeProvider time)
    {
        var processes = new NtProcessSnapshotSource(time);
        var snapshots = new SharedSnapshots(processes, time);
        var sleep = new WindowsSleepLog(time);
        return new WindowsSources
        {
            Snapshots = snapshots,
            OpenEvents = () => (ProcessEventSources.Open(snapshots.Recent, time, out var refusal), refusal),
            Sleep = sleep,
            Memory = new SystemMemoryStatusSource(),
            InterruptTime = static () => InterruptClock.Now,
            Processors = ProcessorInfo.LogicalProcessorCount,
            _owned = { processes, sleep },
        };
    }

    public void Dispose() => _owned.ForEach(static x => x.Dispose());
}
