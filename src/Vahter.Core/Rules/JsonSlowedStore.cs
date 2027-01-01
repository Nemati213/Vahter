using System.Text.Json;
using System.Text.Json.Serialization;
using Vahter.Core.Processes;

namespace Vahter.Core.Rules;

/// <param name="Key">Процесс, которому Vahter понизил приоритет.</param>
/// <param name="AtUtc">Когда.</param>
public sealed record SlowedProcess(ProcessKey Key, DateTime AtUtc);

/// <summary>Кому Vahter понизил приоритет, на диске. Переживает падение Vahter: следующий запуск вернёт как было.</summary>
public interface ISlowedStore
{
    /// <returns>null, если прочитать сейчас не вышло. Считать список пустым тогда нельзя.</returns>
    IReadOnlyList<SlowedProcess>? Get();

    /// <returns>false, если записать не вышло. Тогда понижать приоритет нельзя.</returns>
    bool TrySet(IReadOnlyCollection<SlowedProcess> processes);
}

/// <summary>Список в файле JSON. Файл заменяется целиком, поэтому сбой не оставит половину.</summary>
public sealed class JsonSlowedStore : ISlowedStore
{
    private readonly string _path;

    public JsonSlowedStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = Path.GetFullPath(filePath);
    }

    public IReadOnlyList<SlowedProcess>? Get()
    {
        try
        {
            if (Parse(File.ReadAllBytes(_path)) is { } processes)
                return processes;

            File.Move(_path, _path + ".bad", overwrite: true);
            return [];
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return null;
        }
    }

    public bool TrySet(IReadOnlyCollection<SlowedProcess> processes)
    {
        ArgumentNullException.ThrowIfNull(processes);

        var lines = processes.Select(x => new SlowedLine(x.Key.Pid, x.Key.CreateTime, x.AtUtc)).ToList();
        var temporary = _path + ".tmp";
        try
        {
            // Сбрасывать на сам диск незачем: после выключения компьютера возвращать приоритет уже некому
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(lines, SlowedJson.Default.ListSlowedLine));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return false;
        }
    }

    private static List<SlowedProcess>? Parse(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, SlowedJson.Default.ListSlowedLine)?
                .Where(line => line is { CreateTime: > 0 })
                .Select(line => new SlowedProcess(new ProcessKey(line.Pid, line.CreateTime), line.At))
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException;
}

/// <summary>Приторможенный процесс в том виде, в каком он лежит на диске.</summary>
internal sealed record SlowedLine(int Pid, long CreateTime, DateTime At);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<SlowedLine>))]
internal sealed partial class SlowedJson : JsonSerializerContext;
