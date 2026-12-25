using System.Collections.Concurrent;
using System.ComponentModel;
using Vahter.Core.History;
using Vahter.Core.Processes;
using Vahter.Native.Events;
using static Vahter.Native.Tests.Events.KernelProcessEventsTests;

namespace Vahter.Native.Tests.Events;

/// <summary>Логика источников на поддельном сеансе и поддельных снимках: права администратора не нужны.</summary>
public sealed class EventSourceTests : IDisposable
{
    private static readonly ProcessKey First = new(10, 1000);
    private static readonly ProcessKey Second = new(20, 2000);
    private static readonly ProcessKey Third = new(30, 3000);

    private readonly ManualTime _time = new();
    private readonly FakeSnapshots _snapshots;
    private readonly FakeTrace _trace = new();

    public EventSourceTests() => _snapshots = new FakeSnapshots(_time);

    public void Dispose() => _trace.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Running_come_first_and_nobody_is_told_twice()
    {
        _snapshots.Alive = [First, Second];
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        _trace.Start(Second);
        _trace.Start(Third);
        _trace.Stop(new ProcessKey(99, 1), 0);
        _trace.Stop(First, 7);

        Assert.Equal(First, (await Next<ProcessStarted>(events)).Key);
        Assert.Equal(Second, (await Next<ProcessStarted>(events)).Key);
        var third = await Next<ProcessStarted>(events);
        Assert.Equal((Third, 77, 2, "app.exe"), (third.Key, third.ParentPid, third.SessionId, third.ImageName));
        Assert.Equal(_time.Now, third.AtUtc);
        var exited = await Next<ProcessExited>(events);
        Assert.Equal((First, 7), (exited.Key, exited.ExitCode));
        Assert.Equal(0, source.LostEvents);
    }

    [Fact]
    public async Task Path_is_translated_and_asked_for_only_when_the_event_has_none()
    {
        ImagePaths.TryQueryByPid(Environment.ProcessId, out var own);
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        _trace.Start(First, own!);
        _trace.Start(Second, "Registry");

        var first = await Next<ProcessStarted>(events);
        Assert.Equal(Environment.ProcessPath, first.ImagePath, ignoreCase: true);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), first.ImageName, ignoreCase: true);
        var second = await Next<ProcessStarted>(events);
        Assert.Equal(("Registry", @"C:\20.exe"), (second.ImageName, second.ImagePath));
    }

    [Fact]
    public async Task Loss_becomes_a_gap_and_the_missed_are_found()
    {
        _snapshots.Alive = [First];
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        await Next<ProcessStarted>(events);
        var started = _time.Now;

        // Потеряны два события: Second запустился, First закрылся
        _trace.LostEvents = 2;
        _snapshots.Alive = [Second];
        _time.Advance(EtwEventSource.CheckInterval);
        var lost = await Next<ProcessEventsLost>(events);
        Assert.Equal((started, _time.Now), (lost.SinceUtc, lost.AtUtc));
        Assert.Equal(Second, (await Next<ProcessStarted>(events)).Key);

        // О закрытии верим со второго раза: точное событие могло ещё идти
        _time.Advance(EtwEventSource.CheckInterval);
        var exited = await Next<ProcessExited>(events);
        Assert.Equal((First, null, _time.Now), (exited.Key, exited.ExitCode, exited.AtUtc));
        Assert.Equal(2, source.LostEvents);
    }

    [Fact]
    public async Task Exact_exit_wins_over_the_snapshot()
    {
        _snapshots.Alive = [First, Second];
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        await Next<ProcessStarted>(events);
        await Next<ProcessStarted>(events);

        _snapshots.Alive = [Second];
        _time.Advance(EtwEventSource.CheckInterval);
        _trace.Stop(First, 7);
        await _trace.Drained();
        _time.Advance(EtwEventSource.CheckInterval);
        _trace.Stop(Second, 8);

        Assert.Equal((First, 7), Pair(await Next<ProcessExited>(events)));
        Assert.Equal((Second, 8), Pair(await Next<ProcessExited>(events)));

        static (ProcessKey, int?) Pair(ProcessExited x) => (x.Key, x.ExitCode);
    }

    [Fact]
    public async Task Unreadable_event_counts_as_lost()
    {
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        var next = events.MoveNextAsync();
        _trace.Send(KernelProcessEvents.StartId, 4, [1, 2, 3]);
        _trace.Send(id: 5, version: 0, []);
        await _trace.Drained();
        _time.Advance(EtwEventSource.CheckInterval);

        Assert.True(await next);
        Assert.IsType<ProcessEventsLost>(events.Current);
        Assert.Equal(1, source.LostEvents);
    }

    [Fact]
    public async Task Session_stopped_by_someone_else_is_an_error_and_not_silence()
    {
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        var next = events.MoveNextAsync();
        _trace.Dispose();

        await Assert.ThrowsAsync<IOException>(() => next.AsTask());
    }

    [Fact]
    public async Task Only_one_may_read()
    {
        _snapshots.Alive = [First];
        await using var source = Etw();
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        await Next<ProcessStarted>(events);

        await using var second = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task Snapshots_give_starts_and_exits_and_a_failure_is_a_gap()
    {
        _snapshots.Alive = [First];
        await using var source = new SnapshotEventSource(_snapshots, FakePath, _time);
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        var first = await Next<ProcessStarted>(events);
        Assert.Equal((First, 1, 1, "app.exe", @"C:\10.exe"), (first.Key, first.ParentPid, first.SessionId, first.ImageName, first.ImagePath));

        var next = events.MoveNextAsync();
        _snapshots.Error = new Win32Exception(5);
        _time.Advance(SnapshotEventSource.Interval);
        var failed = _time.Now;
        _time.Advance(SnapshotEventSource.Interval);
        _snapshots.Error = null;
        _snapshots.Alive = [Second];
        _time.Advance(SnapshotEventSource.Interval);

        Assert.True(await next);
        Assert.Equal(new ProcessEventsLost(_time.Now, failed), events.Current);
        Assert.Equal(new ProcessExited(_time.Now, First, null), await Next<ProcessExited>(events));
        Assert.Equal(Second, (await Next<ProcessStarted>(events)).Key);
    }

    [Fact]
    public async Task Without_rights_there_are_still_snapshots()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Проверяется без прав администратора");
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);

        await using var source = ProcessEventSources.Open(snapshots, TimeProvider.System, out var refusal);

        Assert.Equal(ProcessEventOrigin.Snapshots, source.Origin);
        Assert.IsType<UnauthorizedAccessException>(refusal);
    }

    [Fact]
    public async Task Real_process_is_seen_through_snapshots()
    {
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        await using var source = new SnapshotEventSource(snapshots, TimeProvider.System);
        await using var events = source.ReadAllAsync(Cancel).GetAsyncEnumerator(Cancel);
        await Find<ProcessStarted>(events, x => x.Key == CurrentProcessKey.Get());

        ProcessKey key;
        using (var target = TestTargetProcess.Start())
        {
            key = target.Key;
            var started = await Find<ProcessStarted>(events, x => x.Key == key);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Vahter.TestTarget.exe"), started.ImagePath, ignoreCase: true);
            Assert.Equal("Vahter.TestTarget.exe", started.ImageName, ignoreCase: true);
            Assert.Equal(Environment.ProcessId, started.ParentPid);
        }

        await Find<ProcessExited>(events, x => x.Key == key);
    }

    private static async Task<T> Find<T>(IAsyncEnumerator<ProcessEvent> events, Func<T, bool> isIt)
        where T : ProcessEvent
    {
        while (await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), Cancel))
        {
            if (events.Current is T found && isIt(found))
                return found;
        }

        throw new InvalidOperationException("События кончились");
    }

    private static async Task<T> Next<T>(IAsyncEnumerator<ProcessEvent> events)
        where T : ProcessEvent
    {
        Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        return Assert.IsType<T>(events.Current);
    }

    private static string FakePath(ProcessKey key) => $@"C:\{key.Pid}.exe";

    private EtwEventSource Etw() => new(_trace, _snapshots, FakePath, _time);

    private sealed class FakeSnapshots(ManualTime time) : IProcessSnapshotSource
    {
        public volatile IReadOnlyList<ProcessKey> Alive = [];

        public volatile Exception? Error;

        public ProcessSnapshot Capture() => Error is { } error
            ? throw error
            : new ProcessSnapshot(time.Now, 0, [.. Alive.Select(x => new ProcessSample { Key = x, ParentPid = 1, SessionId = 1, ImageName = "app.exe" })]);
    }

    private sealed class FakeTrace : IProcessTrace
    {
        private readonly BlockingCollection<(int Id, int Version, byte[] Data)> _events = [];
        private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _lost;

        public long LostEvents
        {
            get => Interlocked.Read(ref _lost);
            set => Interlocked.Exchange(ref _lost, value);
        }

        public void Start(ProcessKey key, string image = @"\Device\Nowhere\app.exe") =>
            Send(KernelProcessEvents.StartId, 0, Bytes(key.Pid, key.CreateTime, 77, 2, image));

        public void Stop(ProcessKey key, int code) =>
            Send(KernelProcessEvents.StopId, 0, Bytes(key.Pid, key.CreateTime, key.CreateTime + 1, code));

        public void Send(int id, int version, byte[] data) => _events.Add((id, version, data));

        /// <summary>Источник забрал всё, что послано.</summary>
        public Task Drained()
        {
            _events.Add((-1, 0, []));
            return _drained.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        }

        public void Run(Action<int, int, byte[]> onEvent)
        {
            foreach (var (id, version, data) in _events.GetConsumingEnumerable())
            {
                if (id < 0)
                    _drained.TrySetResult();
                else
                    onEvent(id, version, data);
            }
        }

        public void Dispose() => _events.CompleteAdding();
    }

    /// <summary>Часы, которые идут, только когда их двигает тест.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private static readonly DateTime Start = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);

        private readonly Lock _gate = new();
        private readonly List<Timer> _timers = [];
        private long _elapsed;

        public DateTime Now => Start.AddTicks(Interlocked.Read(ref _elapsed));

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, () => callback(state), period);
            timer.Change(dueTime, period);
            return timer;
        }

        /// <summary>Ждёт, пока кто-нибудь заведёт таймер, и доводит часы до его срока.</summary>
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

        private sealed class Timer(ManualTime time, Action callback, TimeSpan period) : ITimer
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
}
