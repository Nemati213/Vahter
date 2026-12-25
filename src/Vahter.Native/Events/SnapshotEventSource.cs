using System.ComponentModel;
using System.Runtime.CompilerServices;
using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Native.Events;

/// <summary>Запасной способ без прав администратора: сравнивает снимки раз в секунду. Процессы короче секунды теряются.</summary>
public sealed class SnapshotEventSource : IProcessEventSource
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly IProcessSnapshotSource _snapshots;
    private readonly TimeProvider _time;
    private readonly KnownProcesses _known;

    public SnapshotEventSource(IProcessSnapshotSource snapshots, TimeProvider time)
        : this(snapshots, ImagePaths.AtStart, time)
    {
    }

    internal SnapshotEventSource(IProcessSnapshotSource snapshots, Func<ProcessKey, string?> pathOf, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(time);
        _snapshots = snapshots;
        _time = time;
        _known = new KnownProcesses(pathOf);
    }

    public ProcessEventOrigin Origin => ProcessEventOrigin.Snapshots;

    public long LostEvents => 0;

    public async IAsyncEnumerable<ProcessEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        DateTime? failedSince = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryCapture(_snapshots) is { } snapshot)
            {
                if (failedSince is { } since)
                    yield return new ProcessEventsLost(snapshot.CapturedAtUtc, since);
                failedSince = null;

                foreach (var processEvent in _known.Reconcile(snapshot, patient: false))
                    yield return processEvent;
            }
            else
            {
                failedSince ??= _time.GetUtcNow().UtcDateTime;
            }

            await Task.Delay(Interval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>null, если снимок не вышел: не хватило памяти или Windows ответила ошибкой. Следующий может получиться.</summary>
    internal static ProcessSnapshot? TryCapture(IProcessSnapshotSource snapshots)
    {
        try
        {
            return snapshots.Capture();
        }
        catch (Exception error) when (error is Win32Exception or InvalidDataException or OutOfMemoryException)
        {
            return null;
        }
    }
}
