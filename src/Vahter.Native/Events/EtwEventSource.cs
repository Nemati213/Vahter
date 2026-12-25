using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Native.Events;

/// <summary>
/// События Windows о запуске и завершении процессов. Видит и те, что живут доли секунды. Нужны права администратора.
/// </summary>
/// <remarks>
/// Каждые несколько секунд сверяется со снимком: потерянное событие иначе оставило бы закрытую программу
/// «запущенной» навсегда. Сеанс остановил кто-то другой: чтение кончается <see cref="IOException"/>, и источник надо
/// открыть заново.
/// </remarks>
public sealed class EtwEventSource : IProcessEventSource
{
    /// <summary>Имя постоянное: сеанс, оставшийся после сбоя, закроется при следующем запуске.</summary>
    public const string SessionName = "Vahter-Process";

    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    private readonly IProcessTrace _trace;
    private readonly IProcessSnapshotSource _snapshots;
    private readonly Func<ProcessKey, string?> _pathOf;
    private readonly TimeProvider _time;
    private readonly KnownProcesses _known;
    private Task _pump = Task.CompletedTask;
    private long _unreadable;
    private long _lost;
    private int _reading;

    /// <exception cref="UnauthorizedAccessException">Нет прав администратора.</exception>
    public EtwEventSource(IProcessSnapshotSource snapshots, TimeProvider time)
        : this(new EtwProcessTrace(SessionName), snapshots, ImagePaths.AtStart, time)
    {
    }

    internal EtwEventSource(IProcessTrace trace, IProcessSnapshotSource snapshots, Func<ProcessKey, string?> pathOf, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(time);
        _trace = trace;
        _snapshots = snapshots;
        _pathOf = pathOf;
        _time = time;
        _known = new KnownProcesses(pathOf);
    }

    public ProcessEventOrigin Origin => ProcessEventOrigin.Etw;

    public long LostEvents => Interlocked.Read(ref _lost);

    public async IAsyncEnumerable<ProcessEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _reading, 1) != 0)
            throw new InvalidOperationException("Читать события может только один");

        var queue = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true });
        try
        {
            // Сеанс открыт ещё в конструкторе, поэтому запуски до снимка ждут в его буфере
            _pump = Task.Factory.StartNew(
                () => Pump(queue.Writer), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            using var timer = _time.CreateTimer(_ => queue.Writer.TryWrite(default), null, CheckInterval, CheckInterval);

            var checkedAt = Now;
            if (SnapshotEventSource.TryCapture(_snapshots) is { } first)
            {
                foreach (var processEvent in _known.Reconcile(first, patient: true))
                    yield return processEvent;
            }

            await foreach (var item in queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (item.Started is { } started)
                {
                    if (_known.Add(started.Key))
                        yield return Describe(started);
                }
                else if (item.Exited is { } exited)
                {
                    if (_known.Remove(exited.Key))
                        yield return exited;
                }
                else
                {
                    var now = Now;
                    foreach (var processEvent in Check(checkedAt, now))
                        yield return processEvent;
                    checkedAt = now;
                }
            }
        }
        finally
        {
            // Дальше читать некому, и копить события незачем
            queue.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _trace.Dispose();
        await _pump.ConfigureAwait(false);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private List<ProcessEvent> Check(DateTime since, DateTime now)
    {
        var events = new List<ProcessEvent>();
        var lost = _trace.LostEvents + Interlocked.Read(ref _unreadable);
        if (lost > LostEvents)
        {
            Interlocked.Exchange(ref _lost, lost);
            events.Add(new ProcessEventsLost(now, since));
        }

        if (SnapshotEventSource.TryCapture(_snapshots) is { } snapshot)
            events.AddRange(_known.Reconcile(snapshot, patient: true));
        return events;
    }

    private ProcessStarted Describe(KernelProcessStart started)
    {
        var path = ImagePaths.ToLongPath(ImagePaths.ToDosPath(started.ImageName));
        return new ProcessStarted(
            Now,
            started.Key,
            started.ParentPid,
            started.SessionId,
            Path.GetFileName(path ?? started.ImageName),
            path ?? _pathOf(started.Key));
    }

    private void Pump(ChannelWriter<Item> queue)
    {
        Exception? error = null;
        try
        {
            _trace.Run((id, version, data) =>
            {
                var item = id switch
                {
                    KernelProcessEvents.StartId => new Item(KernelProcessEvents.ReadStart(version, data), null),
                    KernelProcessEvents.StopId => new Item(null, KernelProcessEvents.ReadStop(version, data)),
                    _ => default,
                };

                if (item != default)
                    queue.TryWrite(item);
                else if (id is KernelProcessEvents.StartId or KernelProcessEvents.StopId)
                    Interlocked.Increment(ref _unreadable);
            });
        }
        catch (Exception reason)
        {
            error = reason;
        }

        queue.TryComplete(new IOException("Сеанс событий Windows остановлен", error));
    }

    /// <summary>Оба поля пустые: пора свериться со снимком.</summary>
    private readonly record struct Item(KernelProcessStart? Started, ProcessExited? Exited);
}
