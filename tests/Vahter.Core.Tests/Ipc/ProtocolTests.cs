using System.Buffers.Binary;
using System.Text;
using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;

namespace Vahter.Core.Tests.Ipc;

public sealed class ProtocolTests
{
    private const string Key = """{"pid":7,"createTime":134000000000000000}""";
    private const string Range = """{"fromUtc":"2026-12-21T02:00:00Z","toUtc":"2026-12-22T02:00:00Z"}""";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public static TheoryData<ServiceRequest> BadRequests()
    {
        var key = Messages.Key;
        var week = Messages.Week;
        var start = Messages.Start;
        var local = new TimeRange(DateTime.SpecifyKind(start, DateTimeKind.Local), week.ToUtc);
        var backwards = new TimeRange(week.ToUtc, week.FromUtc);
        var first = Messages.Focus(0, key);
        return
        [
            new GetStatusRequest(0),
            new GetStatusRequest(-1),
            new GetTopConsumersRequest(1, week, (LoadKind)9, 10),
            new GetTopConsumersRequest(1, week, LoadKind.Cpu, 0),
            new GetActionsRequest(1, week, IpcProtocol.MaxRows + 1),
            new GetMemoryEventsRequest(1, default, 10),
            new GetProcessHistoryRequest(1, key, new TimeRange(start, start + IpcProtocol.MaxHistoryRange + TimeSpan.FromTicks(1))),
            new GetUsageRequest(1, local),
            new GetUsageRequest(1, backwards),
            new GetUsageRequest(1, new TimeRange(start, start)),
            new GetUsageRequest(1, new TimeRange(start, start + IpcProtocol.MaxUsageRange + TimeSpan.FromTicks(1))),
            new ReportFocusRequest(1, []),
            new ReportFocusRequest(1, [null!]),
            new ReportFocusRequest(1, [first, first]),
            new ReportFocusRequest(1, [Messages.Focus(1, key), first]),
            new ReportFocusRequest(1, [first with { ToUtc = first.FromUtc }]),
            new ReportFocusRequest(1, [first with { Key = new ProcessKey(0, 1) }]),
            new ReportFocusRequest(1, [.. Enumerable.Range(0, IpcProtocol.MaxFocusIntervals + 1).Select(x => Messages.Focus(x, null))]),
            new KillRequest(1, default, Confirmed: true),
            new KillTreeRequest(1, new ProcessKey(-4, 1), Confirmed: true),
            new SuspendRequest(1, new ProcessKey(4, 0), Confirmed: true),
            new ResumeRequest(1, new ProcessKey(4, long.MaxValue)),
            new SetPriorityRequest(1, key, (ProcessPriority)5, Confirmed: true),
            new SetAffinityRequest(1, key, 0, Confirmed: true),
        ];
    }

    [Fact]
    public async Task Every_request_arrives_as_it_was_sent()
    {
        AssertAllKinds(typeof(ServiceRequest), Messages.Requests);
        foreach (var request in Messages.Requests)
        {
            using var stream = new MemoryStream();
            await FrameCodec.WriteRequestAsync(stream, request, Cancel);
            stream.Position = 0;

            var frame = await FrameCodec.ReadRequestAsync(stream, TimeProvider.System, Cancel);

            Assert.Equal(FrameStatus.Ok, frame.Status);
            Assert.IsType(request.GetType(), frame.Message);
            Assert.Equivalent(request, frame.Message, strict: true);
        }
    }

    [Fact]
    public async Task Every_response_arrives_as_it_was_sent()
    {
        AssertAllKinds(typeof(ServiceResponse), Messages.Responses);
        foreach (var response in Messages.Responses)
        {
            var frame = await SendAsync(response);

            Assert.Equal(FrameStatus.Ok, frame.Status);
            Assert.IsType(response.GetType(), frame.Message);
            Assert.Equivalent(response, frame.Message, strict: true);
        }
    }

    // По этим двум сообщениям узнают друг друга стороны разных версий: этот тест не править
    [Fact]
    public async Task Hello_and_error_never_change()
    {
        using var stream = new MemoryStream();
        await FrameCodec.WriteRequestAsync(stream, new HelloRequest(1, 7), Cancel);
        await FrameCodec.WriteResponseAsync(stream, new ErrorResponse(1, ServiceError.VersionMismatch), Cancel);

        byte[] expected =
        [
            .. Frame("""{"cmd":"hello","version":7,"id":1}"""),
            .. Frame("""{"kind":"error","error":"VersionMismatch","id":1}"""),
        ];
        Assert.Equal(Encoding.UTF8.GetString(expected), Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("не JSON")]
    [InlineData("""{"id":1}""")]
    [InlineData("""{"cmd":"run","id":1}""")]
    [InlineData("""{"cmd":"Hello","id":1,"version":1}""")]
    [InlineData("""{"cmd":"hello","id":1}""")]
    [InlineData("""{"cmd":"hello","id":1,"version":null}""")]
    [InlineData("""{"cmd":"hello","id":1,"version":"1"}""")]
    [InlineData("""{"cmd":"hello","id":1,"version":1,"path":"cmd.exe"}""")]
    [InlineData("""{"cmd":"hello","id":1,"id":2,"version":1}""")]
    [InlineData("""{"cmd":"hello","id":1,"version":1}{}""")]
    [InlineData("""{"cmd":"hello","id":1,"version":1,}""")]
    [InlineData("""{"cmd":"hello",/**/"id":1,"version":1}""")]
    [InlineData("""{"cmd":"kill","id":1,"key":""" + Key + "}")]
    [InlineData("""{"cmd":"kill","id":1,"key":null,"confirmed":true}""")]
    [InlineData("""{"cmd":"kill","id":1,"key":{"pid":7,"createTime":1,"name":"a"},"confirmed":true}""")]
    [InlineData("""{"cmd":"kill","id":1,"key":[[[[[[[[[[1]]]]]]]]]],"confirmed":true}""")]
    [InlineData("""{"cmd":"setPriority","id":1,"key":""" + Key + ""","priority":"RealTime","confirmed":true}""")]
    [InlineData("""{"cmd":"reportFocus","id":1,"intervals":null}""")]
    [InlineData("""{"cmd":"reportFocus","id":1,"intervals":[{"from":"2026-12-21T02:00:00Z","to":"2026-12-21T02:00:01Z"}]}""")]
    [InlineData("""{"cmd":"getUsage","id":1,"range":{"fromUtc":"вчера","toUtc":"сегодня"}}""")]
    public async Task Anything_unexpected_is_malformed(string json)
    {
        var frame = await ReadRequestAsync(json);

        // У пустого тела нулевая длина, до разбора дело не доходит
        Assert.Equal(json.Length == 0 ? FrameStatus.BadLength : FrameStatus.Malformed, frame.Status);
        Assert.Null(frame.Message);
    }

    [Theory]
    [InlineData("""{"cmd":"kill","id":1,"key":{"pid":7},"confirmed":true}""")]
    [InlineData("""{"cmd":"setPriority","id":1,"key":""" + Key + ""","priority":77,"confirmed":true}""")]
    [InlineData("""{"cmd":"getUsage","id":1,"range":{"fromUtc":"2026-12-21T02:00:00Z"}}""")]
    [InlineData("""{"cmd":"getUsage","id":1,"range":{"fromUtc":"2026-12-21T02:00:00","toUtc":"2026-12-22T02:00:00"}}""")]
    [InlineData("""{"cmd":"getUsage","id":1,"range":{"fromUtc":"2026-12-21T02:00:00+03:00","toUtc":"2026-12-22T02:00:00+03:00"}}""")]
    [InlineData("""{"cmd":"reportFocus","id":1,"intervals":[null]}""")]
    [InlineData("""{"cmd":"getActions","id":1,"range":""" + Range + ""","limit":501}""")]
    public async Task Readable_request_beyond_the_limits_is_invalid(string json)
    {
        var frame = await ReadRequestAsync(json);

        Assert.Equal(FrameStatus.Invalid, frame.Status);
        Assert.Equal(1, frame.Message?.Id);
    }

    [Theory]
    [MemberData(nameof(BadRequests), DisableDiscoveryEnumeration = true)]
    public async Task Request_beyond_the_limits_is_not_even_sent(ServiceRequest request)
    {
        using var stream = new MemoryStream();

        Assert.False(RequestRules.IsValid(request));
        await Assert.ThrowsAsync<ArgumentException>(() => FrameCodec.WriteRequestAsync(stream, request, Cancel));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public async Task Full_focus_report_fits_into_a_request()
    {
        using var stream = new MemoryStream();
        var intervals = Enumerable.Range(0, IpcProtocol.MaxFocusIntervals).Select(x => Messages.Focus(x, Messages.Key));

        await FrameCodec.WriteRequestAsync(stream, new ReportFocusRequest(int.MaxValue, [.. intervals]), Cancel);
        stream.Position = 0;

        Assert.Equal(FrameStatus.Ok, (await FrameCodec.ReadRequestAsync(stream, TimeProvider.System, Cancel)).Status);
    }

    [Fact]
    public async Task Full_lists_with_long_russian_paths_fit_into_a_response()
    {
        var points = Enumerable.Range(0, IpcProtocol.MaxHistoryPoints).Select(Messages.Point);
        ServiceResponse[] full =
        [
            new ActionsResponse(1, [.. Enumerable.Repeat(Messages.Entry(), IpcProtocol.MaxRows)]),
            new TopConsumersResponse(1, new TopConsumers([.. Enumerable.Repeat(Messages.Consumer(), IpcProtocol.MaxRows)], [])),
            new ProcessHistoryResponse(1, new ProcessHistory(TimeSpan.FromSeconds(5), [.. points], [])),
            new UsageResponse(1, Messages.Report(IpcProtocol.MaxRows)),
        ];

        foreach (var response in full)
            Assert.IsType(response.GetType(), (await SendAsync(response)).Message);
    }

    [Fact]
    public async Task Too_long_response_turns_into_an_error()
    {
        var frame = await SendAsync(new UsageResponse(42, Messages.Report(IpcProtocol.MaxRows * 4)));

        Assert.Equal(new ErrorResponse(42, ServiceError.ResponseTooLarge), frame.Message);
    }

    internal static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        return [.. header, .. body];
    }

    private static async Task<FrameRead<ServiceRequest>> ReadRequestAsync(string json)
    {
        using var stream = new MemoryStream(Frame(json));
        return await FrameCodec.ReadRequestAsync(stream, TimeProvider.System, Cancel);
    }

    private static async Task<FrameRead<ServiceResponse>> SendAsync(ServiceResponse response)
    {
        using var stream = new MemoryStream();
        await FrameCodec.WriteResponseAsync(stream, response, Cancel);
        stream.Position = 0;
        return await FrameCodec.ReadResponseAsync(stream, TimeProvider.System, Cancel);
    }

    /// <summary>Новый вид сообщения не останется без проверки.</summary>
    private static void AssertAllKinds(Type root, IEnumerable<object> samples)
    {
        var kinds = root.Assembly.GetTypes().Where(x => x.IsSubclassOf(root) && !x.IsAbstract).Select(x => x.Name).Order();
        Assert.Equal(kinds, samples.Select(x => x.GetType().Name).Order());
    }
}
