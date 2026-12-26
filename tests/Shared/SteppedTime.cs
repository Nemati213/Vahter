namespace Vahter.Tests.Shared;

/// <summary>Часы, которые идут, только когда их двигает тест.</summary>
/// <param name="passed">Сколько уже прошло от начала: так второй запуск видит время после первого.</param>
internal sealed class SteppedTime(TimeSpan passed = default) : TimeProvider
{
    private static readonly DateTime Start = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

    private readonly Lock _gate = new();
    private readonly List<Timer> _timers = [];
    private long _elapsed = passed.Ticks;

    public DateTime Now => Start.AddTicks(Interlocked.Read(ref _elapsed));

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _elapsed);

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, () => callback(state), period);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Ждёт, пока кто-нибудь заведёт таймер ровно на этот срок.</summary>
    public void WaitFor(TimeSpan timeout) => Assert.True(SpinWait.SpinUntil(
        () => { lock (_gate) return _timers.Any(x => x.Due == _elapsed + timeout.Ticks); }, TimeSpan.FromSeconds(30)));

    /// <summary>Ждёт такой таймер и доводит часы до его срока.</summary>
    public void Expire(TimeSpan timeout)
    {
        WaitFor(timeout);
        Advance(timeout);
    }

    /// <summary>Ждёт, пока кто-нибудь заведёт таймер, и двигает часы.</summary>
    public void Advance(TimeSpan time)
    {
        Assert.True(SpinWait.SpinUntil(() => { lock (_gate) return _timers.Count > 0; }, TimeSpan.FromSeconds(30)));
        Timer[] due;
        lock (_gate)
        {
            Interlocked.Add(ref _elapsed, time.Ticks);
            due = [.. _timers.Where(x => x.Due <= _elapsed)];
            foreach (var timer in due)
                timer.Next();
        }

        foreach (var timer in due)
            timer.Fire();
    }

    private sealed class Timer(SteppedTime time, Action callback, TimeSpan period) : ITimer
    {
        public long Due { get; private set; }

        public void Fire() => callback();

        public void Next()
        {
            if (period == Timeout.InfiniteTimeSpan)
                time._timers.Remove(this);
            else
                Due += period.Ticks;
        }

        public bool Change(TimeSpan dueTime, TimeSpan newPeriod)
        {
            lock (time._gate)
            {
                time._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;
                Due = time._elapsed + dueTime.Ticks;
                time._timers.Add(this);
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
