using System.Text.Json.Serialization;
using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Core.Ipc;

/// <summary>
/// Закрытый список того, о чём приложение может просить службу. Команд со строкой для запуска,
/// путём или SQL здесь быть не должно: это дыра для захвата прав администратора.
/// </summary>
/// <param name="Id">Номер, по которому ответ находит свой запрос. Больше нуля, ставит его клиент канала.</param>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "cmd")]
[JsonDerivedType(typeof(HelloRequest), "hello")]
[JsonDerivedType(typeof(GetStatusRequest), "getStatus")]
[JsonDerivedType(typeof(GetTopConsumersRequest), "getTopConsumers")]
[JsonDerivedType(typeof(GetProcessHistoryRequest), "getProcessHistory")]
[JsonDerivedType(typeof(GetActionsRequest), "getActions")]
[JsonDerivedType(typeof(GetMemoryEventsRequest), "getMemoryEvents")]
[JsonDerivedType(typeof(GetUsageRequest), "getUsage")]
[JsonDerivedType(typeof(ReportFocusRequest), "reportFocus")]
[JsonDerivedType(typeof(KillRequest), "kill")]
[JsonDerivedType(typeof(KillTreeRequest), "killTree")]
[JsonDerivedType(typeof(SuspendRequest), "suspend")]
[JsonDerivedType(typeof(ResumeRequest), "resume")]
[JsonDerivedType(typeof(SetPriorityRequest), "setPriority")]
[JsonDerivedType(typeof(SetAffinityRequest), "setAffinity")]
public abstract record ServiceRequest(int Id);

/// <summary>
/// Первый запрос в каждом подключении. Его вид не менять никогда:
/// только по нему стороны разных версий могут понять, что они разные.
/// </summary>
public sealed record HelloRequest(int Id, int Version) : ServiceRequest(Id);

public sealed record GetStatusRequest(int Id) : ServiceRequest(Id);

/// <summary>Кто больше всех грузил ноутбук за отрезок времени.</summary>
public sealed record GetTopConsumersRequest(int Id, TimeRange Range, LoadKind By, int Limit) : ServiceRequest(Id);

/// <summary>График одного процесса.</summary>
public sealed record GetProcessHistoryRequest(int Id, ProcessKey Key, TimeRange Range) : ServiceRequest(Id);

/// <summary>Журнал действий, свежие первыми.</summary>
public sealed record GetActionsRequest(int Id, TimeRange Range, int Limit) : ServiceRequest(Id);

/// <summary>Когда не хватало памяти, свежие первыми.</summary>
public sealed record GetMemoryEventsRequest(int Id, TimeRange Range, int Limit) : ServiceRequest(Id);

/// <summary>Время работы программ. Границы дня и недели считает приложение.</summary>
public sealed record GetUsageRequest(int Id, TimeRange Range) : ServiceRequest(Id);

/// <summary>Какое окно было активным. Сама служба этого не видит.</summary>
/// <param name="Intervals">По порядку времени, без пересечений.</param>
public sealed record ReportFocusRequest(int Id, IReadOnlyList<FocusInterval> Intervals) : ServiceRequest(Id);

/// <summary>
/// Действие над процессом. Служба сама открывает его, сверяет время создания и заново спрашивает политику:
/// решению приложения она не верит.
/// </summary>
public abstract record ProcessActionRequest(int Id, ProcessKey Key) : ServiceRequest(Id);

/// <param name="Confirmed">Человек подтвердил именно это действие. Отказ подтверждением не снимается.</param>
public sealed record KillRequest(int Id, ProcessKey Key, bool Confirmed) : ProcessActionRequest(Id, Key);

/// <summary>Дерево строит служба: список процессов от приложения не принимается.</summary>
/// <param name="Confirmed">Снимает вопрос только о корне.</param>
public sealed record KillTreeRequest(int Id, ProcessKey Key, bool Confirmed) : ProcessActionRequest(Id, Key);

public sealed record SuspendRequest(int Id, ProcessKey Key, bool Confirmed) : ProcessActionRequest(Id, Key);

public sealed record ResumeRequest(int Id, ProcessKey Key) : ProcessActionRequest(Id, Key);

public sealed record SetPriorityRequest(int Id, ProcessKey Key, ProcessPriority Priority, bool Confirmed)
    : ProcessActionRequest(Id, Key);

public sealed record SetAffinityRequest(int Id, ProcessKey Key, ulong Mask, bool Confirmed)
    : ProcessActionRequest(Id, Key);

/// <param name="FromUtc">Начало.</param>
/// <param name="ToUtc">Конец.</param>
/// <param name="Key">Чьё окно. null значит «никто не активен»: рабочий стол, блокировка, погашенный экран.</param>
/// <remarks>Имена в JSON короткие, иначе полный запрос не поместится в предел. Чего приложение не знает, того в списке нет.</remarks>
public sealed record FocusInterval(
    [property: JsonPropertyName("from")] DateTime FromUtc,
    [property: JsonPropertyName("to")] DateTime ToUtc,
    ProcessKey? Key);
