using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vahter.Core.Journal;

namespace Vahter.Core.Rules;

/// <summary>Срабатывания в файле: одно, одна строка JSON. Сами закрытия, как и все действия, есть ещё и в журнале.</summary>
public sealed class JsonLinesRuleLog(string filePath) : IRuleLog
{
    private const long MaxFileBytes = 1024 * 1024;

    // Кириллица в файле остаётся кириллицей: его могут открыть в «Блокноте»
    private static readonly RuleJson Json = new(new JsonSerializerOptions(RuleJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private readonly LinesFile _file = new(filePath, MaxFileBytes);

    public void Write(RuleTrigger trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        _file.Append(JsonSerializer.SerializeToUtf8Bytes(trigger, Json.RuleTrigger));
    }

    public IReadOnlyList<RuleTrigger> ReadRecent(int count) => _file.ReadRecent(count, Parse);

    private static RuleTrigger? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, Json.RuleTrigger);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RuleSet))]
[JsonSerializable(typeof(RuleTrigger))]
internal sealed partial class RuleJson : JsonSerializerContext;
