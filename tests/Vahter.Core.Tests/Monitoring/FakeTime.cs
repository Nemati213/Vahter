namespace Vahter.Core.Tests.Monitoring;

/// <summary>Часы, которые идут, только когда их двигает тест.</summary>
internal sealed class FakeTime : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<FakeTimer> _timers = [];
    private TaskCompletionSource? _armed;
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _now);

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, period);
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Ждёт, пока на этих часах кто-нибудь уснёт. Ждать может только один.</summary>
    public Task WhenAsleep()
    {
        lock (_gate)
        {
            if (_timers.Count > 0)
                return Task.CompletedTask;

            _armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _armed.Task;
        }
    }

    /// <summary>Переводит часы ровно на срок ближайшего будильника.</summary>
    public void AdvanceToNextTimer()
    {
        FakeTimer next;
        lock (_gate)
        {
            next = _timers.MinBy(timer => timer.Due) ?? throw new InvalidOperationException("Никто не спит");
            _timers.Remove(next);
            Interlocked.Exchange(ref _now, Math.Max(_now, next.Due));
        }

        // Не под замком: разбуженный цикл может сразу завести новый будильник
        next.Fire();
    }

    private sealed class FakeTimer(FakeTime time, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._gate)
            {
                time._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;

                Due = time._now + dueTime.Ticks;
                time._timers.Add(this);
                time._armed?.TrySetResult();
                return true;
            }
        }

        public void Dispose()
        {
            lock (time._gate)
                time._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
