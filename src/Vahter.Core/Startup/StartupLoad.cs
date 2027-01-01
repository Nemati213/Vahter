using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Core.Startup;

/// <summary>Сколько сейчас занимает программа со всем, что она запустила.</summary>
public readonly record struct StartupLoad(int Count, ProcessMetrics Total)
{
    /// <summary>Находит программы из автозагрузки среди работающих.</summary>
    /// <param name="entries">Записи автозагрузки.</param>
    /// <param name="frame">Кадр.</param>
    /// <param name="pathOf">Полный путь к файлу процесса, null, если неизвестен.</param>
    public static StartupLoads Measure(IReadOnlyList<StartupEntry> entries, MonitorFrame frame, Func<ProcessKey, string?> pathOf)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(pathOf);

        // Путь спрашиваем только у тех, чьё имя подходит: процессов сотни, а в автозагрузке десятки
        var keys = entries.SelectMany(entry => entry.ProgramKeys).ToHashSet(StringComparer.Ordinal);
        var names = keys.Select(key => key[(key.LastIndexOf('\\') + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var running = frame.Tree.All
            .Where(node => names.Contains(node.Sample.ImageName))
            .Select(node => (Node: node, ProgramIdentity.FromPath(pathOf(node.Key))?.Key))
            .Where(x => x.Key is not null && keys.Contains(x.Key))
            .ToLookup(x => x.Key!, x => x.Node, StringComparer.Ordinal);

        var roots = frame.Programs.SelectMany(program => program.Roots).ToHashSet();
        var loads = new Dictionary<string, StartupLoad>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var load = Sum(entry.ProgramKeys.SelectMany(key => running[key]), roots);
            if (load.Count > 0)
                loads[entry.Id] = load;
        }

        // Одна программа бывает в автозагрузке дважды, а память занимает один раз
        var on = entries.Where(entry => entry.IsOn).SelectMany(entry => entry.ProgramKeys).Distinct(StringComparer.Ordinal);
        return new StartupLoads(loads, Sum(on.SelectMany(key => running[key]), roots));
    }

    /// <summary>Чужая программа внутри, например запущенный отсюда проводник, сюда не входит.</summary>
    private static StartupLoad Sum(IEnumerable<ProcessNode> nodes, HashSet<ProcessKey> roots)
    {
        var seen = new HashSet<ProcessKey>();
        var total = default(ProcessMetrics);
        var pending = new Stack<ProcessNode>(nodes);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node.Key))
                continue;

            total += node.Own;
            foreach (var child in node.Children)
            {
                if (!roots.Contains(child.Key))
                    pending.Push(child);
            }
        }

        return new StartupLoad(seen.Count, total);
    }
}

/// <param name="ById">По <see cref="StartupEntry.Id"/>. Кого здесь нет, тот сейчас не работает.</param>
/// <param name="On">Все включённые вместе.</param>
public sealed record StartupLoads(IReadOnlyDictionary<string, StartupLoad> ById, StartupLoad On);
