using System.Collections.Concurrent;
using System.Diagnostics;
using Vahter.Core.Processes;

namespace Vahter.Native;

/// <summary>Путь и сведения из файла программы. Можно звать из любых потоков.</summary>
public sealed class ProcessDescriber : IProcessDescriber
{
    // Пределы на случай, если Forget не зовут или программы запускаются из всё новых временных папок
    private const int MaxProcesses = 8192;
    private const int MaxFiles = 1024;

    private readonly ConcurrentDictionary<ProcessKey, ProcessDescription> _processes = new();
    private readonly ConcurrentDictionary<string, ProcessDescription> _files = new(StringComparer.OrdinalIgnoreCase);

    public ProcessDescription Describe(ProcessKey key)
    {
        if (_processes.TryGetValue(key, out var known))
            return known;

        // Завершившегося не запоминаем: Forget про него уже не придёт
        if (!TryGetPath(key, out var path))
            return ProcessDescription.Unknown;

        var description = path is null ? ProcessDescription.Unknown : DescribeFile(path);
        return Remember(_processes, MaxProcesses, key, description);
    }

    public void Forget(IReadOnlyCollection<ProcessKey> exited)
    {
        ArgumentNullException.ThrowIfNull(exited);
        foreach (var key in exited)
            _processes.TryRemove(key, out _);
    }

    /// <returns>false, если процесса уже нет.</returns>
    private static bool TryGetPath(ProcessKey key, out string? path)
    {
        path = null;
        var status = ProcessHandles.Open(key, 0, out var handle);
        using (handle)
        {
            if (status == OpenStatus.Gone)
                return false;

            path = handle is null ? null : ImagePaths.FromHandle(handle);
            if (path is not null)
                return true;

            var exists = ImagePaths.TryQueryByPid(key.Pid, out var nativeName);
            path = ImagePaths.ToDosPath(nativeName);
            return exists;
        }
    }

    private ProcessDescription DescribeFile(string path) =>
        _files.TryGetValue(path, out var known) ? known : Remember(_files, MaxFiles, path, ReadFile(path));

    /// <summary>Сведения из самого файла. Исключений не бросает, в сеть не ходит.</summary>
    internal static ProcessDescription ReadFile(string path)
    {
        var description = new ProcessDescription { ImagePath = path };

        // За файлом на сетевой папке не ходим: чтение может зависнуть, а сеть нам не нужна
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return description;

        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            return description with
            {
                ProductDescription = NullIfBlank(version.FileDescription),
                CompanyName = NullIfBlank(version.CompanyName),
            };
        }
        catch (Exception)
        {
            // Файл удалён, закрыт для чтения или испорчен. Контракт обещает ответ без исключений
            return description;
        }
    }

    private static TValue Remember<TKey, TValue>(
        ConcurrentDictionary<TKey, TValue> cache, int limit, TKey key, TValue value)
        where TKey : notnull
    {
        if (cache.Count >= limit)
            cache.Clear();
        return cache.GetOrAdd(key, value);
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
