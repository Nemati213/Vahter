namespace Vahter.Core.Ipc;

/// <summary>Сторона приложения. Можно вызывать из любого потока.</summary>
public interface IServiceClient : IAsyncDisposable
{
    /// <summary>
    /// Подключается сам и сам начинает с <see cref="HelloRequest"/>. До отправки проверяет, что канал создала служба Vahter.
    /// </summary>
    /// <param name="request">Номер в нём неважен: клиент ставит свой.</param>
    /// <returns>
    /// Ответ службы. Нет службы, чужой канал или обрыв: <see cref="ErrorResponse"/>, а не исключение.
    /// Действие после обрыва не повторяется: оно могло уже выполниться.
    /// </returns>
    Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancellationToken);
}
