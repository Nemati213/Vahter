using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Service.Recording;

/// <summary>
/// Кто запущен, по словам событий. Помнит пути и находит тех, о чьём завершении никто не сообщил: такое бывает, когда
/// источник событий пришлось открыть заново. Можно вызывать из разных потоков.
/// </summary>
internal sealed class ProcessRegistry
{
    /// <summary>Столько ждём настоящего события. Источник и сам сверяется со снимком, это запас на случай, если он не смог.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    // Последний замер закрывшегося процесса пишется чуть позже его конца
    private static readonly TimeSpan PathMemory = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Dictionary<ProcessKey, Entry> _entries = [];

    public string? PathOf(ProcessKey key)
    {
        lock (_gate)
            return _entries.GetValueOrDefault(key)?.Path;
    }

    public void Add(ProcessStarted started)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(started.Key, out var known))
                known.Path ??= started.ImagePath;
            else
                _entries.Add(started.Key, new Entry { Path = started.ImagePath });
        }
    }

    public void Remove(ProcessExited exited)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(exited.Key, out var known))
                known.ExitedAt ??= exited.AtUtc;
        }
    }

    /// <returns>Кого давно нет в снимках, а события о завершении не было.</returns>
    public IReadOnlyList<ProcessExited> Check(ProcessSnapshot snapshot)
    {
        var now = snapshot.CapturedAtUtc;
        var current = snapshot.Processes.Select(x => x.Key).ToHashSet();
        var lost = new List<ProcessExited>();
        lock (_gate)
        {
            foreach (var (key, entry) in _entries)
            {
                if (entry.ExitedAt is { } exitedAt)
                {
                    // Часы, переведённые назад, не должны удержать запись навсегда
                    if ((now - exitedAt).Duration() > PathMemory)
                        _entries.Remove(key);
                }
                else if (current.Contains(key))
                {
                    entry.MissingSince = null;
                }
                else if (entry.MissingSince is not { } since || since > now)
                {
                    entry.MissingSince = now;
                }
                else if (now - since >= Patience)
                {
                    entry.ExitedAt = since;
                    lost.Add(new ProcessExited(since, key, null));
                }
            }
        }

        return lost;
    }

    private sealed class Entry
    {
        public string? Path { get; set; }

        public DateTime? MissingSince { get; set; }

        public DateTime? ExitedAt { get; set; }
    }
}
