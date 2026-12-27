using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Tree;

namespace Vahter.Core.Rules;

/// <summary>
/// Процессы одного файла внутри одной программы. Мельче программы намеренно: сборка, которую запустила программа, это
/// отдельная работа, и притормозить её можно, не трогая окно самой программы.
/// </summary>
public sealed record BackgroundJob
{
    // Рисует окна чужих программ, а лежит отдельно от них
    private const string WebViewName = "msedgewebview2.exe";

    /// <summary>Не повторяется в одном кадре. Не разбирать и не показывать.</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }

    public string? Path { get; init; }

    public required ProgramSummary Program { get; init; }

    public required IReadOnlyList<ProcessNode> Members { get; init; }

    /// <summary>Сумма по всем процессам работы, без тех, что они запустили.</summary>
    public required ProcessMetrics Total { get; init; }

    /// <param name="frame">Кадр.</param>
    /// <param name="pathOf">Полный путь к файлу процесса, null, если неизвестен.</param>
    public static IReadOnlyList<BackgroundJob> From(MonitorFrame frame, Func<ProcessKey, string?> pathOf)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(pathOf);

        var roots = new Dictionary<ProcessKey, ProgramSummary>();
        foreach (var program in frame.Programs)
        {
            foreach (var root in program.Roots)
                roots[root] = program;
        }

        var jobs = new Dictionary<(string Program, string File), (ProgramSummary Program, string? Path, List<ProcessNode> Members)>();
        var pending = new Stack<(ProcessNode Node, ProgramSummary? Program)>();
        foreach (var root in frame.Tree.Roots)
            pending.Push((root, null));

        while (pending.TryPop(out var item))
        {
            var (node, inherited) = item;
            var program = roots.GetValueOrDefault(node.Key, inherited!);
            foreach (var child in node.Children)
                pending.Push((child, program));

            // Части ядра притормозить нельзя, и человек их не запускал
            if (program is null || SystemProcesses.Find(node.Sample.ImageName) is { Role: SystemRole.Kernel })
                continue;

            var path = pathOf(node.Key);
            var key = (program.Id, (path ?? node.Sample.ImageName).ToUpperInvariant());
            if (!jobs.TryGetValue(key, out var job))
                jobs.Add(key, job = (program, path, []));
            job.Members.Add(node);
        }

        return [.. jobs.Select(x => new BackgroundJob
        {
            Key = $"{x.Key.Program}|{x.Key.File}",
            Name = x.Value.Members[0].Sample.ImageName,
            Path = x.Value.Path,
            Program = x.Value.Program,
            Members = x.Value.Members,
            Total = x.Value.Members.Aggregate(default(ProcessMetrics), (sum, node) => sum + node.Own),
        })];
    }

    /// <summary>
    /// Нужна ли эта работа окну, в котором сидит человек: тот же файл, помощник из папки той же программы или её WebView2.
    /// Остальное, что программа запустила, это фон, даже если она активна.
    /// </summary>
    /// <param name="active">Работа, которой принадлежит активное окно.</param>
    public bool IsPartOf(BackgroundJob active)
    {
        ArgumentNullException.ThrowIfNull(active);

        if (Program.Id != active.Program.Id)
            return false;

        return Key == active.Key
            || Name.Equals(WebViewName, StringComparison.OrdinalIgnoreCase)
            || (active.Path is { } file
                && Path?.StartsWith(file[..(file.LastIndexOf('\\') + 1)], StringComparison.OrdinalIgnoreCase) == true);
    }
}
