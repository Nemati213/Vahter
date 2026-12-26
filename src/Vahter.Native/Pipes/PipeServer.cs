using System.IO.Pipes;
using System.Security.Principal;
using Vahter.Core.Ipc;
using Windows.Win32;

namespace Vahter.Native.Pipes;

/// <summary>
/// Сторона службы. Пускает одного пользователя, и только с этого компьютера. Владелец канала тот, от чьего имени
/// работает процесс: приложение поверит, только если это SYSTEM.
/// </summary>
public sealed class PipeServer : IServiceListener
{
    // Подключение сорвалось: пауза, чтобы повторяющийся сбой не занял процессор
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    private readonly string _name;
    private readonly SecurityIdentifier _user;
    private readonly TimeProvider _time;

    // Общие на все подключения: иначе предел обходился бы переподключением
    private readonly RequestRate _actions;
    private readonly RequestRate _reads;

    /// <param name="userSid">Кому можно подключаться.</param>
    /// <param name="time">Часы.</param>
    /// <exception cref="ArgumentException">Это не SID.</exception>
    public PipeServer(string userSid, TimeProvider time)
        : this(IpcProtocol.PipeName, userSid, time)
    {
    }

    internal PipeServer(string name, string userSid, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _name = name;
        _user = new SecurityIdentifier(userSid);
        _time = time;
        _actions = new RequestRate(IpcProtocol.ActionsPerSecond, IpcProtocol.ActionBurst, time);
        _reads = new RequestRate(IpcProtocol.ReadsPerSecond, IpcProtocol.ReadsPerSecond, time);
    }

    /// <summary>
    /// Запрос не выполнен из-за ошибки. Клиент видит только <see cref="ServiceError.Internal"/> или обрыв,
    /// подробности для журнала службы. Приходит из разных потоков.
    /// </summary>
    public event Action<Exception>? Failed;

    public async Task RunAsync(IServiceRequestHandler handler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handler);

        using var identity = WindowsIdentity.GetCurrent();
        var access = PipeHandles.DescribeAccess(identity.User!, _user);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipes = new List<NamedPipeServerStream>(IpcProtocol.MaxClients);
        try
        {
            // Все сразу и до конца работы: пока жив хотя бы один, занять имя никто не может
            while (pipes.Count < IpcProtocol.MaxClients)
                pipes.Add(PipeHandles.CreateServer(_name, access, first: pipes.Count == 0));

            var loops = pipes.ConvertAll(pipe => ServeAsync(pipe, handler, stop.Token));

            // Сами они не кончаются. Если один упал, остальные без него не работают: иначе служба тихо потеряла бы подключение
            await Task.WhenAny(loops).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        finally
        {
            foreach (var pipe in pipes)
                await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Принимает клиентов одного за другим. Кончается только с остановкой службы.</summary>
    internal async Task ServeAsync(NamedPipeServerStream pipe, IServiceRequestHandler handler, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // Клиент ушёл раньше, чем его заметили. Для .NET подключения не было, поэтому сбросить его надо напрямую
                PInvoke.DisconnectNamedPipe(pipe.SafePipeHandle);
                await Task.Delay(RetryDelay, _time, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                continue;
            }

            try
            {
                await TalkAsync(pipe, handler, stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                // Клиент пропал, молчит слишком долго или служба останавливается. Обычный конец разговора
            }
            catch (Exception error)
            {
                // Одно сломанное подключение не должно остановить всю службу
                Failed?.Invoke(error);
            }

            pipe.Disconnect();
        }
    }

    private async Task TalkAsync(NamedPipeServerStream pipe, IServiceRequestHandler handler, CancellationToken stop)
    {
        var (status, request) = await ReadAsync(pipe, IpcProtocol.HelloTimeout, stop).ConfigureAwait(false);

        // Чужому не отвечаем ничего
        if (IsGone(status) || PipeCaller.Of(pipe) is not { } caller || caller.UserSid != _user.Value)
            return;

        ServiceError? refusal = (status, request) switch
        {
            (FrameStatus.Ok, HelloRequest { Version: IpcProtocol.Version }) => null,
            (FrameStatus.Ok, HelloRequest) => ServiceError.VersionMismatch,
            (FrameStatus.Ok, _) => ServiceError.HelloRequired,
            _ => ServiceError.BadRequest,
        };
        if (refusal is { } reason)
        {
            await RefuseAsync(pipe, new ErrorResponse(request?.Id ?? 0, reason), stop).ConfigureAwait(false);
            return;
        }

        await WriteAsync(pipe, new HelloResponse(request!.Id, IpcProtocol.Version), stop).ConfigureAwait(false);
        while (true)
        {
            (status, request) = await ReadAsync(pipe, IpcProtocol.IdleTimeout, stop).ConfigureAwait(false);
            if (IsGone(status))
                return;

            if (request is null)
            {
                await RefuseAsync(pipe, new ErrorResponse(0, ServiceError.BadRequest), stop).ConfigureAwait(false);
                return;
            }

            var response = await AnswerAsync(status, request, caller, handler, stop).ConfigureAwait(false);
            await WriteAsync(pipe, response, stop).ConfigureAwait(false);
        }
    }

    private async Task<ServiceResponse> AnswerAsync(
        FrameStatus status, ServiceRequest request, ServiceCaller caller, IServiceRequestHandler handler, CancellationToken stop)
    {
        if (!(request is ProcessActionRequest ? _actions : _reads).TryTake())
            return new ErrorResponse(request.Id, ServiceError.TooManyRequests);
        if (status != FrameStatus.Ok || request is HelloRequest)
            return new ErrorResponse(request.Id, ServiceError.BadRequest);

        try
        {
            return await handler.HandleAsync(request, caller, stop).ConfigureAwait(false);
        }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            Failed?.Invoke(error);
            return new ErrorResponse(request.Id, ServiceError.Internal);
        }
    }

    private async Task<FrameRead<ServiceRequest>> ReadAsync(PipeStream pipe, TimeSpan limit, CancellationToken stop)
    {
        using var patience = new CancellationTokenSource(limit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, patience.Token);
        return await FrameCodec.ReadRequestAsync(pipe, _time, either.Token).ConfigureAwait(false);
    }

    /// <summary>Клиент, который не забирает ответ, держал бы подключение вечно.</summary>
    private async Task WriteAsync(PipeStream pipe, ServiceResponse response, CancellationToken stop)
    {
        using var patience = new CancellationTokenSource(IpcProtocol.FrameTimeout, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, patience.Token);
        await FrameCodec.WriteResponseAsync(pipe, response, either.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Последний ответ в этом подключении. Windows выбросила бы его, если отключить клиента сразу, поэтому сначала ждём,
    /// пока он прочтёт и уйдёт сам.
    /// </summary>
    private async Task RefuseAsync(PipeStream pipe, ErrorResponse refusal, CancellationToken stop)
    {
        await WriteAsync(pipe, refusal, stop).ConfigureAwait(false);

        using var patience = new CancellationTokenSource(IpcProtocol.HelloTimeout, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, patience.Token);
        var ignored = new byte[IpcProtocol.MaxRequestBytes];
        while (await pipe.ReadAsync(ignored, either.Token).ConfigureAwait(false) > 0)
        {
        }
    }

    private static bool IsGone(FrameStatus status) =>
        status is FrameStatus.Closed or FrameStatus.Truncated or FrameStatus.TimedOut;
}
