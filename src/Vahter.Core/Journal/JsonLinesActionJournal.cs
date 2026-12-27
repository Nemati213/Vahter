using System.Text.Encodings.Web;
using System.Text.Json;

namespace Vahter.Core.Journal;

/// <summary>Журнал в файле: одна запись, одна строка JSON.</summary>
public sealed class JsonLinesActionJournal : IActionJournal
{
    internal const long MaxFileBytes = 5 * 1024 * 1024;

    // Кириллица в файле остаётся кириллицей: журнал могут открыть в «Блокноте»
    private static readonly JournalJson Json = new(new JsonSerializerOptions(JournalJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private readonly LinesFile _file;
    private readonly TimeProvider _time;

    public JsonLinesActionJournal(string filePath, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);

        _file = new LinesFile(filePath, MaxFileBytes);
        _time = time;
    }

    public void Write(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Запись без времени в журнале бесполезна
        var line = JournalLine.From(entry.AtUtc == default ? entry with { AtUtc = _time.GetUtcNow().UtcDateTime } : entry);
        _file.Append(JsonSerializer.SerializeToUtf8Bytes(line, Json.JournalLine));
    }

    public IReadOnlyList<JournalEntry> ReadRecent(int count) => _file.ReadRecent(count, Parse);

    private static JournalEntry? Parse(string line)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize(line, Json.JournalLine);
            return parsed is null || parsed.At == default ? null : parsed.ToEntry();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
