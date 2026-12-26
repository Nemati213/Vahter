using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Native.Pipes;
using Vahter.Tests.Shared;

namespace Vahter.Native.Tests.Pipes;

/// <summary>
/// Обе стороны канала внутри теста, у каждого теста своё имя. Службу заменяет сам тест, поэтому владелец канала
/// текущий пользователь, а не SYSTEM.
/// </summary>
public sealed class PipeTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    private static readonly ProcessKey Key = new(10, 1000);

    private readonly string _name = $"Vahter.test.{Guid.NewGuid():N}";
    private readonly SteppedTime _time = new();
    private readonly FakeHandler _handler = new();
    private readonly List<IAsyncDisposable> _opened = [];
    private readonly CancellationTokenSource _patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public PipeTests() => _patience.CancelAfter(Patience);

    /// <summary>Зависший канал роняет тест, а не весь прогон.</summary>
    private CancellationToken Cancel => _patience.Token;

    public async ValueTask DisposeAsync()
    {
        foreach (var opened in Enumerable.Reverse(_opened))
            await opened.DisposeAsync();
        _patience.Dispose();
    }

    [Fact]
    public async Task Request_reaches_the_service_with_the_name_of_the_caller()
    {
        Serve();
        var client = Client();

        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));
        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));

        using var self = Process.GetCurrentProcess();
        Assert.Equal(2, _handler.Calls.Count);
        Assert.All(_handler.Calls, x => Assert.Equal(new ServiceCaller(Me.Value, self.SessionId), x.Caller));
        Assert.All(_handler.Calls, x => Assert.IsType<GetStatusRequest>(x.Request));
    }

    [Fact]
    public async Task Everyone_gets_the_answer_to_their_own_question()
    {
        Serve();
        var client = Client();
        _handler.Answer = async (request, _) =>
        {
            await Task.Yield();
            return new FocusResponse(request.Id, ((KillRequest)request).Key.Pid);
        };

        var answers = await Task.WhenAll(Enumerable.Range(1, IpcProtocol.ActionBurst).Select(async pid =>
            (pid, Answer: await client.SendAsync(new KillRequest(0, new ProcessKey(pid, 1), Confirmed: false), Cancel))));

        Assert.All(answers, x => Assert.Equal(x.pid, Assert.IsType<FocusResponse>(x.Answer).Accepted));
    }

    [Fact]
    public async Task Longest_answer_arrives_whole()
    {
        Serve();
        var path = @"C:\" + new string('Ж', 257);
        var row = new UsageRow(new UsageProgram(path, "Игра.exe", path), TimeSpan.FromHours(1), TimeSpan.Zero, true);
        var report = new UsageReport([.. Enumerable.Repeat(row, 400)], 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
        _handler.Answer = (request, _) => Task.FromResult<ServiceResponse>(new UsageResponse(request.Id, report));

        var answer = Assert.IsType<UsageResponse>(await Client().SendAsync(new GetStatusRequest(0), Cancel));

        Assert.Equal(report.Rows, answer.Report.Rows);
    }

    [Fact]
    public async Task No_service_is_an_ordinary_answer() => await AssertError(ServiceError.Unavailable, Client());

    [Fact]
    public async Task Service_does_not_join_a_foreign_channel()
    {
        await using var foreign = new NamedPipeServerStream(
            _name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var error = await Assert.ThrowsAsync<IOException>(() => new PipeServer(_name, Me.Value, _time).RunAsync(_handler, Cancel));

        // Причина попадёт в журнал Windows: «отказано в доступе», а не «успешно»
        Assert.Equal(5, Assert.IsType<Win32Exception>(error.InnerException).NativeErrorCode);
    }

    [Fact]
    public async Task Foreign_channel_is_told_nothing()
    {
        await using var foreign = PipeHandles.CreateServer(_name, PipeHandles.DescribeAccess(Me, Me), first: true);
        var connected = foreign.WaitForConnectionAsync(Cancel);
        await using var client = new PipeClient(_name, VahterService.Owns, _time);

        await AssertError(ServiceError.UntrustedServer, client);

        await connected;
        Assert.Equal(0, await foreign.ReadAsync(new byte[16], Cancel));
    }

    [Theory]
    [InlineData("""{"cmd":"getStatus","id":7}""", 7, ServiceError.HelloRequired)]
    [InlineData("""{"cmd":"hello","id":7,"version":0}""", 7, ServiceError.VersionMismatch)]
    [InlineData("""{"cmd":"hello","id":0,"version":1}""", 0, ServiceError.BadRequest)]
    [InlineData("""{"cmd":"format","id":7}""", 0, ServiceError.BadRequest)]
    [InlineData("мусор", 0, ServiceError.BadRequest)]
    public async Task Conversation_starts_with_a_proper_hello(string first, int id, ServiceError error)
    {
        Serve();
        var stranger = Connect();
        await stranger.WriteAsync(Frame(first), Cancel);

        // Ответ дошёл, хотя служба сразу после него прощается
        Assert.Equal(new ErrorResponse(id, error), (await ReadAsync(stranger)).Message);
        _time.Expire(IpcProtocol.HelloTimeout);
        Assert.Equal(FrameStatus.Closed, (await ReadAsync(stranger)).Status);
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task Bad_request_does_not_reach_the_service()
    {
        Serve();
        var stranger = await GreetAsync();

        await stranger.WriteAsync(Frame("""{"cmd":"resume","id":5,"key":{"pid":0,"createTime":1}}"""), Cancel);
        Assert.Equal(new ErrorResponse(5, ServiceError.BadRequest), (await ReadAsync(stranger)).Message);
        await stranger.WriteAsync(Hello(6), Cancel);
        Assert.Equal(new ErrorResponse(6, ServiceError.BadRequest), (await ReadAsync(stranger)).Message);
        await stranger.WriteAsync(Frame("""{"cmd":"getStatus","id":7,"path":"C:\\a.exe"}"""), Cancel);
        Assert.Equal(new ErrorResponse(0, ServiceError.BadRequest), (await ReadAsync(stranger)).Message);

        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task Another_user_gets_no_answer()
    {
        // Канал наш, поэтому Windows нас пускает, но служить велено не нам
        Serve(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value);
        var stranger = Connect();
        await stranger.WriteAsync(Hello(1), Cancel);

        Assert.Equal(FrameStatus.Closed, (await ReadAsync(stranger)).Status);
        await AssertError(ServiceError.Unavailable, Client());
        Assert.Empty(_handler.Calls);
    }

    [Fact]
    public async Task Nobody_comes_over_the_network()
    {
        Serve();
        await using var remote = new NamedPipeClientStream("127.0.0.1", _name, PipeDirection.InOut, PipeOptions.Asynchronous);

        var error = await Record.ExceptionAsync(() => remote.ConnectAsync(2000, Cancel));

        // TimeoutException: общий доступ к файлам на этом компьютере выключен, проверять нечего
        Assert.SkipWhen(error is TimeoutException, "Windows не принимает подключения по сети");
        Assert.IsType<UnauthorizedAccessException>(error);
    }

    [Fact]
    public void Access_is_given_to_the_service_and_one_user()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        Assert.Equal(
            $"O:S-1-5-18D:P(D;;FA;;;NU)(A;;0x12019b;;;{Me})(A;;FA;;;S-1-5-18)",
            PipeHandles.DescribeAccess(system, Me));
    }

    [Fact]
    public async Task User_cannot_add_a_channel_of_their_own_next_to_the_service()
    {
        // Права как у приложения: владелец канала здесь мы, но полного доступа нет
        var access = PipeHandles.DescribeAccess(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), Me)
            .Replace("O:S-1-5-18", $"O:{Me}", StringComparison.Ordinal);
        await using var service = PipeHandles.CreateServer(_name, access, first: true);

        Assert.Throws<IOException>(() => PipeHandles.CreateServer(_name, access, first: false));
        await using var client = PipeHandles.TryOpenClient(_name, out _);
        Assert.NotNull(client);
        Assert.True(VahterService.IsOwnedBy(client, Me));
        Assert.False(VahterService.IsOwnedBy(client, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
    }

    [Fact]
    public async Task Silent_client_is_shown_the_door()
    {
        Serve();
        var silent = Connect();
        _time.Expire(IpcProtocol.HelloTimeout);
        Assert.Equal(FrameStatus.Closed, (await ReadAsync(silent)).Status);

        var idle = await GreetAsync();
        _time.Expire(IpcProtocol.IdleTimeout);
        Assert.Equal(FrameStatus.Closed, (await ReadAsync(idle)).Status);

        // Служба уже ждёт запрос, и других коротких таймеров у неё нет
        var stuck = await GreetAsync();
        _time.WaitFor(IpcProtocol.IdleTimeout);
        await stuck.WriteAsync(new byte[] { 1 }, Cancel);
        _time.Expire(IpcProtocol.FrameTimeout);
        Assert.Equal(FrameStatus.Closed, (await ReadAsync(stuck)).Status);
    }

    [Fact]
    public async Task Client_that_does_not_take_the_answer_is_shown_the_door()
    {
        var service = Serve();
        var greedy = await GreetAsync();
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rows = new UsageRow(new UsageProgram(new string('a', 900), "a", "a"), TimeSpan.Zero, TimeSpan.Zero, true);
        _handler.Answer = (request, _) =>
        {
            called.SetResult();
            return Task.FromResult<ServiceResponse>(new UsageResponse(
                request.Id, new UsageReport([.. Enumerable.Repeat(rows, 500)], 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero)));
        };
        await greedy.WriteAsync(Frame("""{"cmd":"getStatus","id":2}"""), Cancel);
        await called.Task;

        _time.Expire(IpcProtocol.FrameTimeout);

        Assert.NotEqual(FrameStatus.Ok, (await ReadAsync(greedy)).Status);
        Assert.Empty(service.Failures);
    }

    [Fact]
    public async Task Limits_are_shared_by_all_connections()
    {
        Serve();
        var (first, second) = (Client(), Client());
        for (var i = 0; i < IpcProtocol.ActionBurst; i++)
            Assert.IsType<FocusResponse>(await first.SendAsync(new ResumeRequest(0, Key), Cancel));

        await AssertError(ServiceError.TooManyRequests, first, new ResumeRequest(0, Key));
        await AssertError(ServiceError.TooManyRequests, second, new ResumeRequest(0, Key));

        // У чтения свой счёт
        for (var i = 0; i < IpcProtocol.ReadsPerSecond; i++)
            Assert.IsType<FocusResponse>(await second.SendAsync(new GetStatusRequest(0), Cancel));
        await AssertError(ServiceError.TooManyRequests, first);

        _time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < IpcProtocol.ActionsPerSecond; i++)
            Assert.IsType<FocusResponse>(await first.SendAsync(new ResumeRequest(0, Key), Cancel));
        await AssertError(ServiceError.TooManyRequests, first, new ResumeRequest(0, Key));
        Assert.Equal(IpcProtocol.ActionBurst + IpcProtocol.ReadsPerSecond + IpcProtocol.ActionsPerSecond, _handler.Calls.Count);
    }

    [Fact]
    public async Task Failure_inside_the_service_stays_inside()
    {
        var service = Serve();
        var client = Client();
        var failure = new InvalidOperationException("Секрет");
        _handler.Answer = (_, _) => throw failure;
        await AssertError(ServiceError.Internal, client);

        // Такой ответ не записать в JSON
        _handler.Answer = (request, _) => Task.FromResult<ServiceResponse>(new ProcessHistoryResponse(
            request.Id, new ProcessHistory(TimeSpan.Zero, [new HistoryPoint(_time.Now, double.NaN, 0, 0, 0, 0, 0)], [])));
        await AssertError(ServiceError.Unavailable, client);

        _handler.Answer = FakeHandler.Accept;
        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));
        Assert.Equal(2, service.Failures.Count);
        Assert.Contains(failure, service.Failures);
    }

    [Fact]
    public async Task Restarted_service_is_found_before_the_action_is_sent()
    {
        var first = Serve();
        var client = Client();
        Assert.IsType<FocusResponse>(await client.SendAsync(new KillRequest(0, Key, Confirmed: true), Cancel));

        // Между действиями клиент ничего не отправляет и сам о перезапуске не узнаёт
        await first.DisposeAsync();
        var second = Serve();
        Assert.IsType<FocusResponse>(await client.SendAsync(new KillRequest(0, Key, Confirmed: true), Cancel));
        Assert.Equal(2, _handler.Calls.Count);

        await second.DisposeAsync();
        await AssertError(ServiceError.Unavailable, client, new KillRequest(0, Key, Confirmed: true));
    }

    [Fact]
    public async Task Action_is_not_repeated_after_a_break()
    {
        var first = Serve();
        var client = Client();
        _handler.Answer = async (_, stop) =>
        {
            first.Stop();
            await Task.Delay(Timeout.Infinite, stop);
            throw new UnreachableException();
        };

        await AssertError(ServiceError.Unavailable, client, new KillRequest(0, Key, Confirmed: true));

        await first.DisposeAsync();
        _handler.Answer = FakeHandler.Accept;
        Serve();
        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));
        Assert.Single(_handler.Calls, x => x.Request is KillRequest);
    }

    [Fact]
    public async Task Hung_service_is_given_up_and_its_late_answer_is_not_mixed_up()
    {
        Serve();
        var client = Client();
        var late = new TaskCompletionSource<ServiceResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handler.Answer = (_, _) => late.Task;
        var waiting = client.SendAsync(new GetStatusRequest(0), Cancel);

        // Иначе часы могли бы сдвинуться ещё во время приветствия
        Assert.True(SpinWait.SpinUntil(() => _handler.Calls.Count == 1, Patience));
        _time.Expire(PipeClient.AnswerTimeout);
        Assert.Equal(ServiceError.Unavailable, Assert.IsType<ErrorResponse>(await waiting).Error);

        using var impatient = new CancellationTokenSource();
        waiting = client.SendAsync(new GetStatusRequest(0), impatient.Token);
        Assert.True(SpinWait.SpinUntil(() => _handler.Calls.Count == 2, Patience));
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        late.SetResult(new FocusResponse(1, 111));
        _handler.Answer = (request, _) => Task.FromResult<ServiceResponse>(new FocusResponse(request.Id, 222));
        Assert.Equal(222, Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel)).Accepted);
    }

    [Fact]
    public async Task Extra_client_waits_for_a_free_place()
    {
        Serve();
        var guests = new List<NamedPipeClientStream>();
        for (var i = 0; i < IpcProtocol.MaxClients; i++)
            guests.Add(await GreetAsync());
        await using var client = new PipeClient(_name, IsMine, TimeProvider.System);

        await AssertError(ServiceError.Unavailable, client);

        var waiting = client.SendAsync(new GetStatusRequest(0), Cancel);
        await guests[2].DisposeAsync();
        Assert.IsType<FocusResponse>(await waiting);
    }

    [Fact]
    public async Task Hurried_guests_do_not_use_up_the_places()
    {
        Serve();
        for (var i = 0; i < 200; i++)
        {
            if (PipeHandles.TryOpenClient(_name, out _) is { } guest)
                await guest.DisposeAsync();
        }

        await using var client = new PipeClient(_name, IsMine, TimeProvider.System);
        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));
    }

    [Fact]
    public async Task Guest_who_left_before_the_service_looked_does_not_block_the_place()
    {
        await using var pipe = PipeHandles.CreateServer(_name, PipeHandles.DescribeAccess(Me, Me), first: true);
        await Connect().DisposeAsync();
        using var stop = new CancellationTokenSource();
        var serving = new PipeServer(_name, Me.Value, TimeProvider.System).ServeAsync(pipe, _handler, stop.Token);

        await using var client = new PipeClient(_name, IsMine, TimeProvider.System);
        Assert.IsType<FocusResponse>(await client.SendAsync(new GetStatusRequest(0), Cancel));

        await stop.CancelAsync();
        await serving.WaitAsync(Cancel);
    }

    [Fact]
    public async Task Closed_client_does_not_wait_for_the_answer()
    {
        Serve();
        var client = Client();
        _handler.Answer = async (_, stop) =>
        {
            await Task.Delay(Timeout.Infinite, stop);
            throw new UnreachableException();
        };
        var waiting = client.SendAsync(new GetStatusRequest(0), Cancel);
        Assert.True(SpinWait.SpinUntil(() => !_handler.Calls.IsEmpty, Patience));

        await client.DisposeAsync();
        await client.DisposeAsync();

        Assert.Equal(ServiceError.Unavailable, Assert.IsType<ErrorResponse>(await waiting).Error);
        await AssertError(ServiceError.Unavailable, client);
    }

    [Fact]
    public void Service_is_found_by_name_without_special_rights()
    {
        Assert.NotEqual(0u, VahterService.FindProcessId("EventLog"));
        Assert.Equal(0u, VahterService.FindProcessId("Vahter.test.нет"));
    }

    private static bool IsMine(NamedPipeClientStream pipe) => VahterService.IsOwnedBy(pipe, Me);

    private async Task AssertError(ServiceError expected, PipeClient client, ServiceRequest? request = null) =>
        Assert.Equal(expected, Assert.IsType<ErrorResponse>(await client.SendAsync(request ?? new GetStatusRequest(0), Cancel)).Error);

    private static byte[] Hello(int id) => Frame($$"""{"cmd":"hello","id":{{id}},"version":{{IpcProtocol.Version}}}""");

    private static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[sizeof(int) + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, sizeof(int));
        return frame;
    }

    private async Task<FrameRead<ServiceResponse>> ReadAsync(PipeStream pipe) =>
        await FrameCodec.ReadResponseAsync(pipe, TimeProvider.System, Cancel);

    private RunningServer Serve(string? user = null) => Opened(new RunningServer(new PipeServer(_name, user ?? Me.Value, _time), _handler));

    private PipeClient Client() => Opened(new PipeClient(_name, IsMine, _time));

    /// <summary>Клиент, который говорит что угодно.</summary>
    private NamedPipeClientStream Connect()
    {
        NamedPipeClientStream? pipe = null;
        Assert.True(SpinWait.SpinUntil(() => (pipe = PipeHandles.TryOpenClient(_name, out _)) is not null, Patience));
        return Opened(pipe!);
    }

    private async Task<NamedPipeClientStream> GreetAsync()
    {
        var pipe = Connect();
        await pipe.WriteAsync(Hello(1), Cancel);
        Assert.Equal(new HelloResponse(1, IpcProtocol.Version), (await ReadAsync(pipe)).Message);
        return pipe;
    }

    private T Opened<T>(T opened)
        where T : IAsyncDisposable
    {
        _opened.Add(opened);
        return opened;
    }

    private sealed class RunningServer : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _running;

        public RunningServer(PipeServer server, IServiceRequestHandler handler)
        {
            server.Failed += Failures.Enqueue;
            _running = server.RunAsync(handler, _stop.Token);
        }

        public ConcurrentQueue<Exception> Failures { get; } = [];

        public void Stop() => _stop.Cancel();

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _running.WaitAsync(Patience, CancellationToken.None);
        }
    }

    private sealed class FakeHandler : IServiceRequestHandler
    {
        public volatile Func<ServiceRequest, CancellationToken, Task<ServiceResponse>> Answer = Accept;

        public ConcurrentQueue<(ServiceRequest Request, ServiceCaller Caller)> Calls { get; } = [];

        public static Task<ServiceResponse> Accept(ServiceRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<ServiceResponse>(new FocusResponse(request.Id, 0));

        public Task<ServiceResponse> HandleAsync(ServiceRequest request, ServiceCaller caller, CancellationToken cancellationToken)
        {
            Calls.Enqueue((request, caller));
            return Answer(request, cancellationToken);
        }
    }
}
