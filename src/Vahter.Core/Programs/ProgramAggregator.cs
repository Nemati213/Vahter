using Vahter.Core.Processes;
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

    // Имя файла не говорит, что за программа в них работает: каждый корень считается отдельной
    private static readonly HashSet<string> ShellsAndRuntimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "bash", "sh", "wsl", "conhost", "OpenConsole", "WindowsTerminal",
        "node", "python", "pythonw", "java", "javaw", "dotnet", "wscript", "cscript", "mshta",
        "rundll32", "msiexec", "perl", "ruby", "php",
    };

    private readonly Func<ProcessKey, string?> _pathOf;

    /// <param name="pathOf">Полный путь к файлу процесса, null, если неизвестен. Зовётся для корней в каждом кадре.</param>
    public ProgramAggregator(Func<ProcessKey, string?> pathOf)
    {
        ArgumentNullException.ThrowIfNull(pathOf);
        _pathOf = pathOf;
    }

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
                var id = GetId(node);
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

    private string GetId(ProcessNode root)
    {
        // С путём такой ключ не совпадёт: в нём нет обратной черты
        if (IsShellOrRuntime(root.Sample.ImageName) || _pathOf(root.Key) is not { Length: > 0 } path)
            return root.Key.ToString();

        return path.ToUpperInvariant();
    }

    /// <summary>Через неё Windows и человек открывают остальные программы: сказать «её запустил Проводник» значит ничего не сказать.</summary>
    internal static bool IsLauncher(string imageName) => Launchers.Contains(imageName);

    /// <summary>Оболочка или среда: по имени файла не понять, что за программа внутри.</summary>
    public static bool IsShellOrRuntime(string imageName)
    {
        ArgumentNullException.ThrowIfNull(imageName);
        var name = imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName[..^4] : imageName;

        // У Python номер версии бывает прямо в имени: python3.12.exe
        return ShellsAndRuntimes.Contains(name) || name.StartsWith("python3", StringComparison.OrdinalIgnoreCase);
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
