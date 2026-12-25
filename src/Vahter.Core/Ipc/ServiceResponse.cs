using System.Text.Json.Serialization;
using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Journal;

namespace Vahter.Core.Ipc;

/// <param name="Id">Номер запроса. 0, если запрос не удалось прочитать.</param>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ErrorResponse), "error")]
[JsonDerivedType(typeof(HelloResponse), "hello")]
[JsonDerivedType(typeof(StatusResponse), "status")]
[JsonDerivedType(typeof(TopConsumersResponse), "topConsumers")]
[JsonDerivedType(typeof(ProcessHistoryResponse), "processHistory")]
[JsonDerivedType(typeof(ActionsResponse), "actions")]
[JsonDerivedType(typeof(MemoryEventsResponse), "memoryEvents")]
[JsonDerivedType(typeof(UsageResponse), "usage")]
[JsonDerivedType(typeof(FocusResponse), "focus")]
[JsonDerivedType(typeof(ActionResponse), "action")]
[JsonDerivedType(typeof(TreeResponse), "tree")]
public abstract record ServiceResponse(int Id);

/// <summary>Служба не выполнила запрос. Вид, как и у <see cref="HelloRequest"/>, не менять.</summary>
/// <remarks>Отказ политики сюда не попадает: это обычный исход действия в <see cref="ActionResponse"/>.</remarks>
public sealed record ErrorResponse(int Id, ServiceError Error) : ServiceResponse(Id);

public sealed record HelloResponse(int Id, int Version) : ServiceResponse(Id);

public sealed record StatusResponse(int Id, ServiceStatus Status) : ServiceResponse(Id);

public sealed record TopConsumersResponse(int Id, TopConsumers Top) : ServiceResponse(Id);

public sealed record ProcessHistoryResponse(int Id, ProcessHistory History) : ServiceResponse(Id);

public sealed record ActionsResponse(int Id, IReadOnlyList<JournalEntry> Entries) : ServiceResponse(Id);

public sealed record MemoryEventsResponse(int Id, IReadOnlyList<MemoryEvent> Events) : ServiceResponse(Id);

public sealed record UsageResponse(int Id, UsageReport Report) : ServiceResponse(Id);

/// <param name="Accepted">
/// Сколько отрезков засчитано. Меньше присланного: остальные из будущего, слишком старые, уже учтены или процесс службе неизвестен.
/// </param>
public sealed record FocusResponse(int Id, int Accepted) : ServiceResponse(Id);

public sealed record ActionResponse(int Id, ActionResult Result) : ServiceResponse(Id);

public sealed record TreeResponse(int Id, TreeResult Result) : ServiceResponse(Id);

/// <summary>Почему нет ответа. Текст для человека лежит в ресурсах, здесь только код.</summary>
public enum ServiceError
{
    /// <summary>Сбой внутри службы. Подробности только в её журнале.</summary>
    Internal,

    /// <summary>Запрос не разобран или нарушает пределы.</summary>
    BadRequest,

    /// <summary>Первым пришёл не <see cref="HelloRequest"/>.</summary>
    HelloRequired,

    /// <summary>Приложение и служба разных версий.</summary>
    VersionMismatch,

    /// <summary>Запросы идут слишком часто.</summary>
    TooManyRequests,

    /// <summary>Действия через службу выключены. Включает их человек с правами администратора.</summary>
    ActionsDisabled,

    /// <summary>История не открылась. Причина в <see cref="ServiceStatus.History"/>.</summary>
    HistoryUnavailable,

    /// <summary>Ответ не поместился в предел.</summary>
    ResponseTooLarge,

    /// <summary>Служба не запущена или не отвечает. Этот код ставит клиент, по каналу он не ходит.</summary>
    Unavailable,

    /// <summary>Канал создала не служба Vahter. Этот код ставит клиент, по каналу он не ходит.</summary>
    UntrustedServer,
}
