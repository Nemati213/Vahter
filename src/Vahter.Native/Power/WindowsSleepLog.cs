using System.ComponentModel;
using Vahter.Core.History;
using Vahter.Core.Usage;

namespace Vahter.Native.Power;

/// <summary>
/// Сон и выключение из журнала System. Прав администратора не требует. Первое чтение проходит весь журнал,
/// следующие только новое, поэтому держать один экземпляр. Можно вызывать из любого потока.
/// </summary>
public sealed class WindowsSleepLog : ISleepLog, IDisposable
{
    private readonly Lock _gate = new();
    private readonly SleepTimeline _timeline = new();
    private readonly EventLogReader _log;
    private readonly TimeProvider _time;

    public WindowsSleepLog(TimeProvider time)
        : this(time, new EventLogReader("System", PowerEvents.Query))
    {
    }

    internal WindowsSleepLog(TimeProvider time, EventLogReader log)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _log = log;
    }

    public IReadOnlyList<TimeRange>? Read(DateTime sinceUtc)
    {
        lock (_gate)
        {
            try
            {
                foreach (var record in _log.ReadNew())
                {
                    if (PowerEvents.Parse(record) is { } powerEvent)
                        _timeline.Add(powerEvent);
                }
            }
            catch (Win32Exception)
            {
                return null;
            }

            return _timeline.After(sinceUtc, _time.GetUtcNow().UtcDateTime);
        }
    }

    public void Dispose()
    {
        lock (_gate)
            _log.Dispose();
    }
}
