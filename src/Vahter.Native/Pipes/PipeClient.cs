using System.IO.Pipes;
using Vahter.Core.Ipc;
using Windows.Win32.Foundation;

namespace Vahter.Native.Pipes;

/// <summary>
/// Сторона приложения. Держит одно подключение и открывает его заново, когда служба перезапустилась.
/// Запросы идут по одному.
/// </summary>
public sealed class PipeClient : IServiceClient
{
    /// <summary>Дольше ответа не ждём: служба зависла.</summary>
    internal static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(15);

    // Все подключения службы заняты: ждём недолго, освободиться они могут и нескоро
    private const int ConnectAttempts = 10;
    private static readonly TimeSpan ConnectDelay = TimeSpan.FromMilliseconds(100);

    private readonly string _name;
    private readonly Func<NamedPipeClientStream, bool> _isTrusted;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private NamedPipeClientStream? _pipe;
    private int _lastId;

    public PipeClient(TimeProvider time)
        : this(IpcProtocol.PipeName, VahterService.Owns, time)
    {
    }

    internal PipeClient(string name, Func<NamedPipeClientStream, bool> isTrusted, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _name = name;
        _isTrusted = isTrusted;
        _time = time;
    }

    public async Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Дальше всегда в фоновом потоке: вызвать могут и из потока интерфейса, а проверка службы занимает время
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            if (_closing.IsCancellationRequested)
                return Error(ServiceError.Unavailable);

            // Служба перезапустилась или закрыла молчавшее подключение. Узнать об этом надо до отправки:
            // после неё уже не понять, выполнено ли действие
            if (_pipe is not null && !PipeHandles.IsQuiet(_pipe))
                Drop();
            if (_pipe is null && await ConnectAsync(cancellationToken).ConfigureAwait(false) is { } refusal)
                return Error(refusal);

            return await ExchangeAsync(request, cancellationToken).ConfigureAwait(false) ?? Error(ServiceError.Unavailable);
        }
        finally
        {
            _turn.Release();
        }

        ErrorResponse Error(ServiceError error) => new(request.Id, error);
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await _turn.WaitAsync().ConfigureAwait(false);
        Drop();
        _turn.Release();
    }

    /// <summary>null, если подключились.</summary>
    private async Task<ServiceError?> ConnectAsync(CancellationToken cancellationToken)
    {
        _pipe = await OpenAsync(cancellationToken).ConfigureAwait(false);
        if (_pipe is null)
            return ServiceError.Unavailable;

        if (!_isTrusted(_pipe))
        {
            Drop();
            return ServiceError.UntrustedServer;
        }

        var answer = await ExchangeAsync(new HelloRequest(0, IpcProtocol.Version), cancellationToken).ConfigureAwait(false);
        if (answer is HelloResponse { Version: IpcProtocol.Version })
            return null;

        Drop();
        return answer switch
        {
            HelloResponse => ServiceError.VersionMismatch,
            ErrorResponse refusal => refusal.Error,
            _ => ServiceError.Unavailable,
        };
    }

    private async Task<NamedPipeClientStream?> OpenAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var pipe = PipeHandles.TryOpenClient(_name, out var error);
            if (error != WIN32_ERROR.ERROR_PIPE_BUSY || attempt == ConnectAttempts)
                return pipe;

            await Task.Delay(ConnectDelay, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// null, если канал оборвался или служба не ответила. Тогда подключение закрыто: опоздавший ответ иначе достался бы
    /// следующему запросу.
    /// </summary>
    private async Task<ServiceResponse?> ExchangeAsync(ServiceRequest request, CancellationToken cancellationToken)
    {
        _lastId = _lastId == int.MaxValue ? 1 : _lastId + 1;
        var numbered = request with { Id = _lastId };
        using var patience = new CancellationTokenSource(AnswerTimeout, _time);
        using var any = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token, patience.Token);
        var answered = false;
        try
        {
            await FrameCodec.WriteRequestAsync(_pipe!, numbered, any.Token).ConfigureAwait(false);
            var (_, response) = await FrameCodec.ReadResponseAsync(_pipe!, _time, any.Token).ConfigureAwait(false);
            answered = response?.Id == numbered.Id;
            return answered ? response : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (!answered)
                Drop();
        }
    }

    private void Drop()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
