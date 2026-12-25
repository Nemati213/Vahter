using System.Text.Json;
using Vahter.Core.Processes;

namespace Vahter.Core.Suspension;

/// <summary>Список замороженных в файле JSON. Файл заменяется целиком, поэтому сбой не оставит половину списка.</summary>
public sealed class JsonSuspendedProcessStore : ISuspendedProcessStore
{
    private readonly Lock _gate = new();
    private readonly string _path;

    // null, пока файл не удалось прочитать. Считать его пустым нельзя: первая же запись стёрла бы список замороженных
    private Dictionary<ProcessKey, SuspendedProcess>? _items;

    public JsonSuspendedProcessStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = Path.GetFullPath(filePath);
    }

    internal string BadPath => _path + ".bad";

    public IReadOnlyList<SuspendedProcess> GetAll()
    {
        lock (_gate)
            return Load() is { } items ? [.. items.Values] : [];
    }

    public SuspendedProcess? Find(ProcessKey key)
    {
        lock (_gate)
            return Load()?.GetValueOrDefault(key);
    }

    public bool TrySet(SuspendedProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);

        lock (_gate)
        {
            if (Load() is not { } items)
                return false;

            var changed = new Dictionary<ProcessKey, SuspendedProcess>(items) { [process.Key] = process };
            if (!TrySave(changed))
                return false;

            _items = changed;
            return true;
        }
    }

    public void Remove(ProcessKey key)
    {
        lock (_gate)
        {
            // Не записалось на диск: лишняя запись безвредна, её уберёт Prune
            if (Load() is { } items && items.Remove(key))
                TrySave(items);
        }
    }

    public void Prune(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // В настоящем снимке всегда кто-то есть. Пустой значит, что снимок не удался
        if (snapshot.Processes.Count == 0)
            return;

        lock (_gate)
        {
            if (Load() is not { Count: > 0 } items)
                return;

            // Замороженного уже после снимка в нём может не быть, хотя он жив
            var alive = snapshot.Processes.Select(x => x.Key).ToHashSet();
            var gone = items.Values
                .Where(x => !alive.Contains(x.Key) && x.SuspendedAtUtc <= snapshot.CapturedAtUtc)
                .ToList();
            if (gone.Count == 0)
                return;

            foreach (var process in gone)
                items.Remove(process.Key);
            TrySave(items);
        }
    }

    private static Dictionary<ProcessKey, SuspendedProcess>? Parse(byte[] bytes)
    {
        try
        {
            var lines = JsonSerializer.Deserialize(bytes, SuspendedJson.Default.ListSuspendedLine);
            if (lines is null)
                return null;

            var items = new Dictionary<ProcessKey, SuspendedProcess>();
            foreach (var line in lines)
            {
                if (line is not { Count: > 0 })
                    continue;

                var key = new ProcessKey(line.Pid, line.CreateTime);
                items[key] = new SuspendedProcess(key, line.Name ?? string.Empty, line.Count, line.SuspendedAt);
            }

            return items;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsDiskError(Exception e) => e is IOException or UnauthorizedAccessException;

    private Dictionary<ProcessKey, SuspendedProcess>? Load()
    {
        if (_items is not null)
            return _items;

        try
        {
            _items = Parse(File.ReadAllBytes(_path));
            if (_items is null)
            {
                File.Move(_path, BadPath, overwrite: true);
                _items = [];
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            _items = [];
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return null;
        }

        return _items;
    }

    private bool TrySave(Dictionary<ProcessKey, SuspendedProcess> items)
    {
        var lines = items.Values
            .Select(x => new SuspendedLine(x.Key.Pid, x.Key.CreateTime, x.ImageName, x.Count, x.SuspendedAtUtc))
            .ToList();
        var temporary = _path + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, lines, SuspendedJson.Default.ListSuspendedLine);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (IsDiskError(e))
        {
            return false;
        }
    }
}
