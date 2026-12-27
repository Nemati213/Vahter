using Vahter.Core.History;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Программа, какой её видят правила. Состоит из тех же процессов, что и на странице «Программы»,
/// но узнаётся и после обновления, которое сменило папку с номером версии.
/// </summary>
public sealed record WatchedProgram
{
    /// <summary>Не повторяется в одном списке. Не разбирать и не показывать.</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }

    public string? Path { get; init; }

    /// <summary>Самый старый первый.</summary>
    public required IReadOnlyList<ProcessKey> Roots { get; init; }

    /// <summary>Выделенная память.</summary>
    public required long PrivateBytes { get; init; }

    /// <summary>Память в оперативке. Общие страницы нескольких процессов посчитаны несколько раз.</summary>
    public required long WorkingSetBytes { get; init; }

    /// <summary>Доля процессора всей машины с прошлого кадра. null: программа только запустилась, и мерить ещё не с чем.</summary>
    public double? CpuPercent { get; init; }

    /// <summary>Что это за программа, для своего правила. null: узнать её в следующий раз будет не по чему.</summary>
    public UsageProgram? Identity { get; init; }

    /// <summary>node, java, cmd: по имени файла не понять, что внутри, поэтому каждый запуск сам по себе.</summary>
    public required bool IsManyInside { get; init; }

    /// <param name="programs">Программы из кадра.</param>
    /// <param name="pathOf">Полный путь к файлу процесса, null, если неизвестен.</param>
    public static IReadOnlyList<WatchedProgram> From(IReadOnlyList<ProgramSummary> programs, Func<ProcessKey, string?> pathOf)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(pathOf);

        var found = new Dictionary<string, WatchedProgram>(StringComparer.Ordinal);
        foreach (var program in programs)
        {
            // Части ядра: сжатая память других программ росла бы вместе с ними
            if (SystemProcesses.Find(program.ImageName) is { Role: SystemRole.Kernel })
                continue;

            var next = Create(program, pathOf(program.Roots[0]));

            // Две версии одной программы рядом: так бывает сразу после обновления
            found[next.Key] = found.TryGetValue(next.Key, out var other) ? Join(other, next) : next;
        }

        return [.. found.Values];
    }

    /// <summary>null, если узнать её в следующий раз будет не по чему.</summary>
    internal static UsageProgram? IdentityOf(ProgramSummary program, string? path) =>
        ProgramAggregator.IsShellOrRuntime(program.ImageName) ? null : ProgramIdentity.FromPath(path);

    private static WatchedProgram Create(ProgramSummary program, string? path)
    {
        var identity = IdentityOf(program, path);
        return new WatchedProgram
        {
            Key = identity?.Key ?? program.Id,
            Name = program.ImageName,
            Path = path,
            Roots = program.Roots,
            PrivateBytes = program.Total.PrivateBytes,
            WorkingSetBytes = program.Total.WorkingSetBytes,
            CpuPercent = program.Total.HasRates ? program.Total.CpuPercent : null,
            Identity = identity,
            IsManyInside = ProgramAggregator.IsShellOrRuntime(program.ImageName),
        };
    }

    private static WatchedProgram Join(WatchedProgram a, WatchedProgram b) => a with
    {
        Roots = [.. a.Roots.Concat(b.Roots).OrderBy(root => root.CreateTime).ThenBy(root => root.Pid)],
        PrivateBytes = a.PrivateBytes + b.PrivateBytes,
        WorkingSetBytes = a.WorkingSetBytes + b.WorkingSetBytes,
        CpuPercent = a.CpuPercent is null && b.CpuPercent is null ? null : (a.CpuPercent ?? 0) + (b.CpuPercent ?? 0),
    };
}
