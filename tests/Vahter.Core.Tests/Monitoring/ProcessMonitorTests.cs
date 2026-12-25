using System.Threading.Channels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tests.Tree;

namespace Vahter.Core.Tests.Monitoring;

public sealed class ProcessMonitorTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Source_and_subscriber_errors_do_not_stop_the_loop()
    {
        var events = Channel.CreateUnbounded<string>();
        await using var monitor = Create(new Source { FailFirst = true });
        monitor.CaptureFailed += e => events.Writer.TryWrite(e.Message);
        monitor.FrameReady += _ => throw new InvalidOperationException("subscriber");
        monitor.FrameReady += _ => events.Writer.TryWrite("frame");

        monitor.Start(TimeSpan.FromHours(1));
        monitor.Start(TimeSpan.FromHours(1));
        Assert.Equal("source", await Read(events));

        monitor.RequestRefresh();
        Assert.Equal("subscriber", await Read(events));
        Assert.Equal("frame", await Read(events));
        Assert.NotNull(monitor.LastFrame);
    }

    [Fact]
    public async Task Dispose_from_a_handler_does_not_hang()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = Create(new Source());
        monitor.FrameReady += _ =>
        {
            monitor.DisposeAsync().AsTask().GetAwaiter().GetResult();
            done.TrySetResult();
        };

        monitor.Start(TimeSpan.FromHours(1));

        await done.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await monitor.DisposeAsync().AsTask().WaitAsync(Limit, TestContext.Current.CancellationToken);
    }

    private static Task<string> Read(Channel<string> events) =>
        events.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
            .WaitAsync(Limit, TestContext.Current.CancellationToken);

    private static ProcessMonitor Create(Source source) => new(
        source,
        source,
        Samples.Builder(),
        new ProgramAggregator(),
        new MemoryPressureEvaluator(),
        TimeProvider.System);

    private sealed class Source : IProcessSnapshotSource, IMemoryStatusSource
    {
        public bool FailFirst { get; set; }

        public ProcessSnapshot Capture()
        {
            if (FailFirst)
            {
                FailFirst = false;
                throw new InvalidOperationException("source");
            }

            return Samples.Snapshot(1, Samples.Process(10, 0, 1));
        }

        public MemoryStatus Read() => new(100, 50, 50, 100);
    }
}
