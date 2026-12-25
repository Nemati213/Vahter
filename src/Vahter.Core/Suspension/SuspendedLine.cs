using System.Text.Json.Serialization;

namespace Vahter.Core.Suspension;

/// <summary>Замороженный процесс в том виде, в каком он лежит на диске.</summary>
internal sealed record SuspendedLine(int Pid, long CreateTime, string? Name, int Count, DateTime SuspendedAt);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(List<SuspendedLine>))]
internal sealed partial class SuspendedJson : JsonSerializerContext;
