using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Vahter.Core.Ipc;

public enum FrameStatus
{
    /// <summary>Другая сторона закрыла канал между кадрами. Обычный конец разговора.</summary>
    Closed,

    /// <summary>Канал оборвался посреди кадра.</summary>
    Truncated,

    /// <summary>Остаток кадра не пришёл за <see cref="IpcProtocol.FrameTimeout"/>.</summary>
    TimedOut,

    /// <summary>Длина нулевая, отрицательная или больше предела.</summary>
    BadLength,

    /// <summary>Внутри не то, что мы ждём: не JSON, чужая команда, лишнее или забытое поле.</summary>
    Malformed,

    /// <summary>Запрос разобран, но нарушает пределы. Номер для ответа взять из него можно.</summary>
    Invalid,

    Ok,
}

/// <param name="Status">Что вышло.</param>
/// <param name="Message">Есть при <see cref="FrameStatus.Ok"/> и <see cref="FrameStatus.Invalid"/>.</param>
/// <remarks>После любого другого исхода подключение остаётся только закрыть.</remarks>
public readonly record struct FrameRead<T>(FrameStatus Status, T? Message = null)
    where T : class;

/// <summary>
/// Кадр: 4 байта длины (младший первым) и JSON в UTF-8. Плохой кадр это обычный результат, а не исключение.
/// Сбой самого канала приходит как <see cref="IOException"/>.
/// </summary>
public static class FrameCodec
{
    private const int HeaderBytes = sizeof(int);

    // Кириллица в путях остаётся как есть: в виде \u0000 она втрое длиннее, и ответ мог бы не поместиться
    private static readonly IpcJson Json = new(new JsonSerializerOptions(IpcJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    /// <summary>Запрос со статусом <see cref="FrameStatus.Ok"/> уже проверен по пределам протокола.</summary>
    /// <remarks>Начала кадра ждёт, пока не отменят: простой ограничивает вызвавший.</remarks>
    public static async Task<FrameRead<ServiceRequest>> ReadRequestAsync(
        Stream stream, TimeProvider time, CancellationToken cancellationToken)
    {
        var frame = await ReadAsync(stream, IpcProtocol.MaxRequestBytes, Json.ServiceRequest, time, cancellationToken)
            .ConfigureAwait(false);
        return frame.Message is null || RequestRules.IsValid(frame.Message)
            ? frame
            : frame with { Status = FrameStatus.Invalid };
    }

    public static Task<FrameRead<ServiceResponse>> ReadResponseAsync(
        Stream stream, TimeProvider time, CancellationToken cancellationToken) =>
        ReadAsync(stream, IpcProtocol.MaxResponseBytes, Json.ServiceResponse, time, cancellationToken);

    /// <exception cref="ArgumentException">Служба такой запрос не примет: ошибка в приложении.</exception>
    public static Task WriteRequestAsync(Stream stream, ServiceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(request);

        if (!RequestRules.IsValid(request) || Encode(request, Json.ServiceRequest, IpcProtocol.MaxRequestBytes) is not { } frame)
            throw new ArgumentException("Запрос нарушает пределы протокола", nameof(request));

        return stream.WriteAsync(frame, cancellationToken).AsTask();
    }

    /// <summary>Вместо ответа длиннее предела уходит <see cref="ServiceError.ResponseTooLarge"/>.</summary>
    public static Task WriteResponseAsync(Stream stream, ServiceResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(response);

        var frame = Encode(response, Json.ServiceResponse, IpcProtocol.MaxResponseBytes)
            ?? Encode(new ErrorResponse(response.Id, ServiceError.ResponseTooLarge), Json.ServiceResponse, IpcProtocol.MaxResponseBytes);
        return stream.WriteAsync(frame, cancellationToken).AsTask();
    }

    /// <summary>null, если сообщение длиннее предела.</summary>
    private static byte[]? Encode<T>(T message, JsonTypeInfo<T> type, int maxBytes)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, type);
        if (json.Length > maxBytes)
            return null;

        var frame = new byte[HeaderBytes + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, json.Length);
        json.CopyTo(frame, HeaderBytes);
        return frame;
    }

    private static async Task<FrameRead<T>> ReadAsync<T>(
        Stream stream, int maxBytes, JsonTypeInfo<T> type, TimeProvider time, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(time);

        var header = new byte[HeaderBytes];
        var started = await stream.ReadAsync(header, cancellationToken).ConfigureAwait(false);
        if (started == 0)
            return new(FrameStatus.Closed);

        using var patience = new CancellationTokenSource(IpcProtocol.FrameTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, patience.Token);
        try
        {
            if (!await FillAsync(stream, header.AsMemory(started), either.Token).ConfigureAwait(false))
                return new(FrameStatus.Truncated);

            // До выделения памяти: длину назвала другая сторона
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length <= 0 || length > maxBytes)
                return new(FrameStatus.BadLength);

            var body = new byte[length];
            if (!await FillAsync(stream, body, either.Token).ConfigureAwait(false))
                return new(FrameStatus.Truncated);

            return Parse(body, type) is { } message ? new(FrameStatus.Ok, message) : new(FrameStatus.Malformed);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(FrameStatus.TimedOut);
        }
    }

    private static async Task<bool> FillAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken) =>
        await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false) == buffer.Length;

    private static T? Parse<T>(byte[] body, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(body, type);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // NotSupportedException: команда не названа, и создавать пришлось бы абстрактный запрос
            return null;
        }
    }
}
