using System.Text;

namespace Vahter.Core.Journal;

/// <summary>
/// Файл, где одна запись это одна строка. Когда вырастает, становится старым, а прежний старый удаляется.
/// Сбой диска не бросает: то, о чём запись, уже случилось.
/// </summary>
internal sealed class LinesFile
{
    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;

    public LinesFile(string filePath, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = Path.GetFullPath(filePath);
        _maxBytes = maxBytes;
    }

    private string OldPath => _path + ".old";

    /// <param name="text">Строка в UTF-8, без перевода строки.</param>
    public void Append(byte[] text)
    {
        byte[] bytes = [.. text, (byte)'\n'];

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                RotateIfFull(bytes.Length);
                Write(bytes);
            }
            catch (Exception e) when (IsDiskError(e))
            {
            }
        }
    }

    /// <summary>Последние записи, свежие первыми.</summary>
    /// <param name="count">Не больше стольких.</param>
    /// <param name="parse">null, если строка испорчена: она пропускается.</param>
    public IReadOnlyList<T> ReadRecent<T>(int count, Func<string, T?> parse)
        where T : class
    {
        var entries = new List<T>();
        lock (_gate)
        {
            ReadBackwards(_path, count, parse, entries);
            ReadBackwards(OldPath, count, parse, entries);
        }

        return entries;
    }

    private static void ReadBackwards<T>(string path, int count, Func<string, T?> parse, List<T> entries)
        where T : class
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
            if (parse(lines[i]) is { } entry)
                entries.Add(entry);
        }
    }

    private static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException;

    private void RotateIfFull(int incoming)
    {
        var file = new FileInfo(_path);
        if (!file.Exists || file.Length + incoming <= _maxBytes)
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

    private void Write(byte[] bytes)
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
