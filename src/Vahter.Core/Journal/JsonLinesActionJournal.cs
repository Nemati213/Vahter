using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Vahter.Core.Journal;

/// <summary>Журнал в файле: одна запись, одна строка JSON. Когда файл вырастает, он становится старым, а прежний старый удаляется.</summary>
public sealed class JsonLinesActionJournal : IActionJournal
{
    internal const long MaxFileBytes = 5 * 1024 * 1024;

    // Кириллица в файле остаётся кириллицей: журнал могут открыть в «Блокноте»
    private static readonly JournalJson Json = new(new JsonSerializerOptions(JournalJson.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly TimeProvider _time;

    public JsonLinesActionJournal(string filePath, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(time);

        _path = Path.GetFullPath(filePath);
        _time = time;
    }

    internal string OldPath => _path + ".old";

    public void Write(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Запись без времени в журнале бесполезна
        var line = JournalLine.From(entry.AtUtc == default ? entry with { AtUtc = _time.GetUtcNow().UtcDateTime } : entry);
        byte[] bytes = [.. JsonSerializer.SerializeToUtf8Bytes(line, Json.JournalLine), (byte)'\n'];

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                RotateIfFull(bytes.Length);
                Append(bytes);
            }
            catch (Exception e) when (IsDiskError(e))
            {
                // Действие уже сделано, сбой диска не должен его срывать
            }
        }
    }

    public IReadOnlyList<JournalEntry> ReadRecent(int count)
    {
        var entries = new List<JournalEntry>();
        lock (_gate)
        {
            ReadBackwards(_path, count, entries);
            ReadBackwards(OldPath, count, entries);
        }

        return entries;
    }

    private static void ReadBackwards(string path, int count, List<JournalEntry> entries)
    {
        if (entries.Count >= count)
            return;

        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
                lines.Add(line);
        }
        catch (Exception e) when (IsDiskError(e))
        {
            // Файла ещё нет или он сейчас недоступен: показываем то, что успели прочитать
        }

        for (var i = lines.Count - 1; i >= 0 && entries.Count < count; i--)
        {
            if (Parse(lines[i]) is { } entry)
                entries.Add(entry);
        }
    }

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

    private static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException;

    private void RotateIfFull(int incoming)
    {
        var file = new FileInfo(_path);
        if (!file.Exists || file.Length + incoming <= MaxFileBytes)
            return;

        try
        {
            File.Move(_path, OldPath, overwrite: true);
        }
        catch (Exception e) when (IsDiskError(e))
        {
            // Файл кто-то читает: лучше вырасти чуть больше предела, чем потерять запись
        }
    }

    private void Append(byte[] bytes)
    {
        using var stream = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);

        // После сбоя последняя строка могла оборваться, и новая запись приклеилась бы к ней
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
                bytes = [(byte)'\n', .. bytes];
        }

        stream.Seek(0, SeekOrigin.End);
        stream.Write(bytes);
    }
}
