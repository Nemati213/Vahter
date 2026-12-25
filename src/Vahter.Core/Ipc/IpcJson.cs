using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vahter.Core.Ipc;

/// <summary>
/// Строгий разбор: лишнее поле, повтор поля, пропуск обязательного и null на месте значения это ошибка.
/// </summary>
/// <remarks>
/// Вычисляемые свойства (<c>StartedAtUtc</c>, <c>Succeeded</c>) не пишутся. null пропускать при записи нельзя:
/// другая сторона сочтёт поле забытым.
/// </remarks>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Strict,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    IgnoreReadOnlyProperties = true,
    MaxDepth = IpcProtocol.MaxJsonDepth)]
[JsonSerializable(typeof(ServiceRequest))]
[JsonSerializable(typeof(ServiceResponse))]
internal sealed partial class IpcJson : JsonSerializerContext;
