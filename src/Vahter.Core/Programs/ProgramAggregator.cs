using Vahter.Core.Tree;

namespace Vahter.Core.Programs;

public sealed class ProgramAggregator : IProgramAggregator
{
    // Их дети: отдельные программы. Оболочек и терминалов здесь нет намеренно
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "services.exe", "svchost.exe", "wininit.exe", "winlogon.exe",
        "smss.exe", "csrss.exe", "userinit.exe", "sihost.exe", "System",
    };

    public IReadOnlyList<ProgramSummary> Aggregate(ProcessTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        var pending = new Stack<(ProcessNode Node, Group? Inherited)>();
        foreach (var root in tree.Roots)
            pending.Push((root, null));

        while (pending.TryPop(out var item))
        {
            var (node, inherited) = item;
            var isLauncher = Launchers.Contains(node.Sample.ImageName);

            var group = inherited;
            if (group is null || isLauncher)
            {
                var id = node.Sample.ImageName.ToLowerInvariant();
                if (!groups.TryGetValue(id, out group))
                    groups.Add(id, group = new Group(id));
                group.Roots.Add(node);
            }

            group.Count++;
            group.Total += node.Own;

            foreach (var child in node.Children)
                pending.Push((child, isLauncher ? null : group));
        }

        return [.. groups.Values
            .Select(Summarize)
            .OrderByDescending(p => p.Total.PrivateBytes)
            .ThenBy(p => p.Id, StringComparer.Ordinal)];
    }

    private static ProgramSummary Summarize(Group group)
    {
        group.Roots.Sort(static (a, b) =>
        {
            var byTime = a.Key.CreateTime.CompareTo(b.Key.CreateTime);
            return byTime != 0 ? byTime : a.Key.Pid.CompareTo(b.Key.Pid);
        });

        return new ProgramSummary
        {
            Id = group.Id,
            ImageName = group.Roots[0].Sample.ImageName,
            Roots = group.Roots.ConvertAll(n => n.Key),
            ProcessCount = group.Count,
            Total = group.Total,
        };
    }

    private sealed class Group(string id)
    {
        public string Id { get; } = id;

        public List<ProcessNode> Roots { get; } = [];

        public int Count { get; set; }

        public ProcessMetrics Total { get; set; }
    }
}
