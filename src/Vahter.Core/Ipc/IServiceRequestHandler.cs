namespace Vahter.Core.Ipc;

/// <summary>Кто прислал запрос. Берётся из маркера доступа подключения, а не по PID: PID клиента можно подделать.</summary>
/// <param name="UserSid">Пользователь.</param>
/// <param name="SessionId">Его сеанс Windows.</param>
public sealed record ServiceCaller(string UserSid, int SessionId);

/// <summary>Выполняет запросы. Вызывается из разных потоков: подключений может быть несколько.</summary>
public interface IServiceRequestHandler
{
    /// <summary>
    /// Сюда доходят только запросы, которые разобраны, не нарушают пределов и частоты и пришли от разрешённого пользователя.
    /// <see cref="HelloRequest"/> остаётся в канале.
    /// </summary>
    Task<ServiceResponse> HandleAsync(ServiceRequest request, ServiceCaller caller, CancellationToken cancellationToken);
}

/// <summary>Сторона службы: создаёт канал, проверяет клиентов и передаёт запросы дальше.</summary>
public interface IServiceListener
{
    /// <summary>
    /// Работает до отмены. Имя канала уже занято: исключение <see cref="IOException"/>, к чужому каналу не подключается.
    /// </summary>
    Task RunAsync(IServiceRequestHandler handler, CancellationToken cancellationToken);
}
