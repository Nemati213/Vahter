using System.Threading.Channels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tests.Tree;

namespace Vahter.Core.Tests.Monitoring;

public sealed class ProcessMonitorTests : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly FakeTime _time = new();
    private readonly Channel<TimeSpan> _frames = Channel.CreateUnbounded<TimeSpan>();
    private readonly Machine _machine;
    private readonly ProcessMonitor _monitor;

    public ProcessMonitorTests()
    {
        _machine = new Machine(_time);
        _monitor = new ProcessMonitor(
            _machine,
            _machine,
            Samples.Builder(),
            new ProgramAggregator(_ => null),
            new MemoryPressureEvaluator(),
            _machine,
            _time);
    }

    public ValueTask DisposeAsync() => _monitor.DisposeAsync();

    [Fact]
    public async Task Source_and_subscriber_errors_do_not_stop_the_loop()
    {
        var events = Channel.CreateUnbounded<string>();
        _machine.FailFirst = true;
        _monitor.CaptureFailed += e => events.Writer.TryWrite(e.Message);
        _monitor.FrameReady += _ => throw new InvalidOperationException("subscriber");
        _monitor.FrameReady += _ => events.Writer.TryWrite("frame");

        _monitor.Start(Hour);
        _monitor.Start(Hour);
        Assert.Equal("source", await Read(events));

        await Asleep();
        _monitor.RequestRefresh();
        _time.AdvanceToNextTimer();
        Assert.Equal("subscriber", await Read(events));
        Assert.Equal("frame", await Read(events));
        Assert.NotNull(_monitor.LastFrame);
    }

    [Fact]
    public async Task Dispose_from_a_handler_does_not_hang()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _monitor.FrameReady += _ =>
        {
            _monitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
            done.TrySetResult();
        };

        _monitor.Start(Hour);

        await InTime(done.Task);
        await InTime(_monitor.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task Early_requests_wait_for_the_gap_and_make_one_frame()
    {
        Start(Hour);
        Assert.Equal(TimeSpan.Zero, await RunToFrame());

        _monitor.RequestRefresh();
        _monitor.SetInterval(Hour);
        _monitor.RequestRefresh();
        _time.AdvanceToNextTimer();

        Assert.Equal(Gap, await Read(_frames));
        Assert.Equal(Gap + Hour, await RunToFrame());
    }

    [Fact]
    public async Task Request_made_during_a_frame_waits_for_the_gap()
    {
        var isFirst = true;
        _monitor.FrameReady += _ =>
        {
            if (isFirst)
                _monitor.RequestRefresh();
            isFirst = false;
        };

        Start(Hour);

        Assert.Equal(TimeSpan.Zero, await Read(_frames));
        await Asleep();
        _time.AdvanceToNextTimer();
        Assert.Equal(Gap, await Read(_frames));
    }

    [Fact]
    public async Task Short_interval_does_not_break_the_gap()
    {
        Start(TimeSpan.FromMilliseconds(1));

        Assert.Equal(TimeSpan.Zero, await RunToFrame());
        Assert.Equal(Gap, await RunToFrame());
        Assert.Equal(2 * Gap, await RunToFrame());
    }

    [Fact]
    public async Task Request_wakes_a_sleeping_loop_at_once()
    {
        await StartAndPassTheGap();

        _monitor.RequestRefresh();

        Assert.Equal(Gap, await Read(_frames));
        Assert.Equal(Gap + Hour, await RunToFrame());
    }

    [Fact]
    public async Task New_interval_wakes_a_sleeping_loop_and_stays()
    {
        await StartAndPassTheGap();

        _monitor.SetInterval(TimeSpan.FromSeconds(2));

        Assert.Equal(Gap, await Read(_frames));
        Assert.Equal(Gap + TimeSpan.FromSeconds(2), await RunToFrame());
        Assert.Equal(Gap + TimeSpan.FromSeconds(4), await RunToFrame());
    }

    [Fact]
    public async Task Stop_does_not_wait_for_the_gap()
    {
        Start(Hour);
        await RunToFrame();
        _monitor.RequestRefresh();

        // Часы стоят: дождаться паузы остановка не смогла бы
        await InTime(_monitor.DisposeAsync().AsTask());

        Assert.False(_frames.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Exited_processes_are_forgotten_one_frame_later()
    {
        var stays = Samples.Process(10, 0, 1);
        var exits = Samples.Process(20, 0, 2);
        _machine.Processes = [stays, exits];
        Start(TimeSpan.FromSeconds(1));
        await RunToFrame();

        _machine.Processes = [stays, Samples.Process(20, 0, 3)];
        await RunToFrame();
        Assert.Empty(_machine.Forgotten);

        await RunToFrame();
        await RunToFrame();
        Assert.Equal([exits.Key], _machine.Forgotten);
    }

    private static Task<T> Read<T>(Channel<T> channel) =>
        InTime(channel.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask());

    private static Task InTime(Task task) => task.WaitAsync(Limit, TestContext.Current.CancellationToken);

    private static Task<T> InTime<T>(Task<T> task) => task.WaitAsync(Limit, TestContext.Current.CancellationToken);

    private void Start(TimeSpan interval)
    {
        _monitor.FrameReady += frame => _frames.Writer.TryWrite(frame.CapturedAtUtc - DateTime.UnixEpoch);
        _monitor.Start(interval);
    }

    /// <summary>После первого кадра цикл спит до срока, и пауза уже прошла.</summary>
    private async Task StartAndPassTheGap()
    {
        Start(Hour);
        await RunToFrame();
        _time.AdvanceToNextTimer();
        await Asleep();
    }

    private Task Asleep() => InTime(_time.WhenAsleep());

    /// <summary>Двигает часы от будильника к будильнику до ближайшего кадра. Возвращает его время.</summary>
    private async Task<TimeSpan> RunToFrame()
    {
        while (true)
        {
            // Цикл уснул, значит все кадры до этого места уже отданы
            await Asleep();
            if (_frames.Reader.TryRead(out var at))
                return at;
            _time.AdvanceToNextTimer();
        }
    }

    private sealed class Machine(TimeProvider time) : IProcessSnapshotSource, IMemoryStatusSource, IProcessDescriber
    {
        public bool FailFirst { get; set; }

        public ProcessSample[] Processes { get; set; } = [Samples.Process(10, 0, 1)];

        public List<ProcessKey> Forgotten { get; } = [];

        public ProcessSnapshot Capture()
        {
            if (FailFirst)
            {
                FailFirst = false;
                throw new InvalidOperationException("source");
            }

            return new ProcessSnapshot(time.GetUtcNow().UtcDateTime, time.GetTimestamp(), Processes);
        }

        public MemoryStatus Read() => new(100, 50, 50, 100);

        public ProcessDescription Describe(ProcessKey key) => ProcessDescription.Unknown;

        public void Forget(IReadOnlyCollection<ProcessKey> exited) => Forgotten.AddRange(exited);
    }
}
