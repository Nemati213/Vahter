using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Native.Events;

public static class ProcessEventSources
{
    /// <summary>События Windows, а если их не дали, снимки. Что вышло, видно по <see cref="IProcessEventSource.Origin"/>.</summary>
    /// <param name="snapshots">Снимки процессов.</param>
    /// <param name="time">Часы.</param>
    /// <param name="refusal">Почему не вышло с событиями Windows: нет прав или заняты все сеансы. Для журнала.</param>
    public static IProcessEventSource Open(IProcessSnapshotSource snapshots, TimeProvider time, out Exception? refusal)
    {
        try
        {
            refusal = null;
            return new EtwEventSource(snapshots, time);
        }
        catch (Exception error) when (error is not ArgumentException)
        {
            refusal = error;
            return new SnapshotEventSource(snapshots, time);
        }
    }
}
