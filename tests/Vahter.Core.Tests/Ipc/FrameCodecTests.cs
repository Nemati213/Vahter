using System.Buffers.Binary;
using System.IO.Pipelines;
using Vahter.Core.Ipc;
using Vahter.Core.Tests.Monitoring;

namespace Vahter.Core.Tests.Ipc;

public sealed class FrameCodecTests
{
    private static readonly byte[] Hello = ProtocolTests.Frame("""{"cmd":"hello","id":1,"version":1}""");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Frames_go_one_after_another_until_the_channel_closes()
    {
        using var stream = new MemoryStream([.. Hello, .. Hello]);

        Assert.Equal(FrameStatus.Ok, await ReadAsync(stream));
        Assert.Equal(FrameStatus.Ok, await ReadAsync(stream));
        Assert.Equal(FrameStatus.Closed, await ReadAsync(stream));
    }

    [Fact]
    public async Task Frame_may_arrive_byte_by_byte()
    {
        var pipe = new Pipe();
        using var stream = pipe.Reader.AsStream();
        var reading = ReadAsync(stream);

        foreach (var part in Hello)
        {
            Assert.False(reading.IsCompleted);
            await pipe.Writer.WriteAsync(new[] { part }, Cancel);
        }

        Assert.Equal(FrameStatus.Ok, await reading);
    }

    [Fact]
    public async Task Broken_off_frame_is_truncated()
    {
        for (var length = 1; length < Hello.Length; length++)
        {
            using var stream = new MemoryStream(Hello[..length]);
            Assert.Equal(FrameStatus.Truncated, await ReadAsync(stream));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    [InlineData(IpcProtocol.MaxRequestBytes + 1)]
    public async Task Bad_length_is_refused_before_the_body(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var stream = new MemoryStream([.. header, .. new byte[8192]]);

        Assert.Equal(FrameStatus.BadLength, await ReadAsync(stream));
        Assert.Equal(4, stream.Position);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public async Task Stuck_frame_times_out(int arrived)
    {
        var time = new FakeTime();
        var pipe = new Pipe();
        using var stream = pipe.Reader.AsStream();
        await pipe.Writer.WriteAsync(Hello.AsMemory(0, arrived), Cancel);

        var reading = FrameCodec.ReadRequestAsync(stream, time, Cancel);
        await time.WhenAsleep().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        Assert.False(reading.IsCompleted);
        time.AdvanceToNextTimer();

        Assert.Equal(FrameStatus.TimedOut, (await reading).Status);
        Assert.Equal(IpcProtocol.FrameTimeout, time.GetUtcNow() - DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task Cancelling_the_wait_is_not_a_timeout()
    {
        using var stop = new CancellationTokenSource();
        var idle = new Pipe();
        var stuck = new Pipe();
        await stuck.Writer.WriteAsync(Hello.AsMemory(0, 6), Cancel);
        using var idleStream = idle.Reader.AsStream();
        using var stuckStream = stuck.Reader.AsStream();

        var first = FrameCodec.ReadRequestAsync(idleStream, new FakeTime(), stop.Token);
        var second = FrameCodec.ReadRequestAsync(stuckStream, new FakeTime(), stop.Token);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    private static async Task<FrameStatus> ReadAsync(Stream stream) =>
        (await FrameCodec.ReadRequestAsync(stream, TimeProvider.System, Cancel)).Status;
}
