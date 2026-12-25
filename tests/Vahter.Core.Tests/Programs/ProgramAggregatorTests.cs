using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tree;
using static Vahter.Core.Tests.Tree.Samples;

namespace Vahter.Core.Tests.Programs;

public sealed class ProgramAggregatorTests
{
    [Fact]
    public void Launcher_children_are_separate_programs_and_same_paths_merge()
    {
        var tree = Tree(
            Process(10, 0, 1, "explorer.exe", bytes: 1),
            Process(20, 10, 3, "chrome.exe", bytes: 10),
            Process(21, 20, 4, "chrome.exe", bytes: 20),
            Process(30, 99, 2, "Chrome.exe", bytes: 30),
            Process(40, 10, 5, "notepad.exe", bytes: 2),
            Process(41, 40, 6, "node.exe", bytes: 3));

        var programs = Aggregate(tree, key => key.Pid switch
        {
            10 => @"C:\Windows\explorer.exe",
            20 => @"C:\Chrome\chrome.exe",
            30 => @"c:\CHROME\Chrome.exe",
            40 => @"C:\Windows\notepad.exe",
            _ => null,
        });

        Assert.Equal(["Chrome.exe", "notepad.exe", "explorer.exe"], programs.Select(p => p.ImageName));
        Assert.Equal([30, 20], programs[0].Roots.Select(k => k.Pid));
        Assert.Equal([3, 2, 1], programs.Select(p => p.ProcessCount));
        AssertNothingIsLost(tree, programs);
    }

    [Fact]
    public void Same_file_name_in_another_folder_is_another_program()
    {
        var tree = Tree(Process(20, 0, 1, "app.exe"), Process(30, 0, 2, "app.exe"));

        var programs = Aggregate(tree, key => $@"C:\{key.Pid}\app.exe");

        Assert.Equal(2, programs.Count);
        AssertNothingIsLost(tree, programs);
    }

    [Fact]
    public void Unknown_path_never_merges()
    {
        var tree = Tree(Process(20, 0, 1, "app.exe"), Process(30, 0, 2, "app.exe"), Process(31, 30, 3, "app.exe"));

        var programs = Aggregate(tree, _ => null);

        Assert.Equal([1, 2], programs.Select(p => p.ProcessCount).Order());
        AssertNothingIsLost(tree, programs);
    }

    [Theory]
    [InlineData("cmd.exe")]
    [InlineData("PowerShell.exe")]
    [InlineData("pwsh.exe")]
    [InlineData("bash")]
    [InlineData("sh.exe")]
    [InlineData("wsl.exe")]
    [InlineData("conhost.exe")]
    [InlineData("OpenConsole.exe")]
    [InlineData("WindowsTerminal.exe")]
    [InlineData("node.exe")]
    [InlineData("python.exe")]
    [InlineData("pythonw.exe")]
    [InlineData("python3.exe")]
    [InlineData("python3.12.exe")]
    [InlineData("java.exe")]
    [InlineData("javaw.exe")]
    [InlineData("dotnet.exe")]
    [InlineData("wscript.exe")]
    [InlineData("cscript.exe")]
    [InlineData("mshta.exe")]
    [InlineData("rundll32.exe")]
    [InlineData("msiexec.exe")]
    [InlineData("perl.exe")]
    [InlineData("ruby.exe")]
    [InlineData("php.exe")]
    public void Every_shell_and_runtime_root_is_its_own_program(string name)
    {
        var tree = Tree(
            Process(10, 0, 1, "explorer.exe"),
            Process(20, 10, 2, name),
            Process(21, 20, 3, name),
            Process(30, 10, 4, name),
            Process(31, 30, 5, "tool.exe"));

        var programs = Aggregate(tree, key => key.Pid == 10 ? @"C:\Windows\explorer.exe" : @"C:\Same\path.exe");

        Assert.Equal([10, 20, 30], programs.Select(p => Assert.Single(p.Roots).Pid).Order());
        Assert.Equal([1, 2, 2], programs.OrderBy(p => p.Roots[0].Pid).Select(p => p.ProcessCount));
        AssertNothingIsLost(tree, programs);
    }

    [Fact]
    public void Similar_name_is_not_a_runtime()
    {
        var tree = Tree(Process(20, 0, 1, "nodepad.exe"), Process(30, 0, 2, "nodepad.exe"));

        Assert.Single(Aggregate(tree, _ => @"C:\Tools\nodepad.exe"));
    }

    [Fact]
    public void Id_survives_other_processes_coming_and_going()
    {
        // Путь одного файла приходит в разном регистре, и первым может оказаться любой из корней
        static string? PathOf(ProcessKey key) => key.Pid switch
        {
            20 => @"C:\Tools\App.exe",
            30 => @"c:\tools\app.exe",
            _ => null,
        };
        ProcessSample[] all =
        [
            Process(20, 0, 1, "app.exe"), Process(30, 0, 2, "app.exe"),
            Process(40, 0, 3, "cmd.exe"), Process(50, 0, 4, "cmd.exe"), Process(60, 0, 5, "secret.exe"),
        ];

        var before = Aggregate(Tree(all), PathOf);
        var after = Aggregate(Tree([.. all.Reverse()]), PathOf);
        var withoutOldest = Aggregate(Tree(all[1..]), PathOf);

        Assert.Equal(4, before.Count);
        Assert.Equal(before.Select(p => p.Id).Order(), after.Select(p => p.Id).Order());
        Assert.Equal(before.Select(p => p.Id).Order(), withoutOldest.Select(p => p.Id).Order());
    }

    private static ProcessTree Tree(params ProcessSample[] processes) => Builder().Build(null, Snapshot(1, processes));

    private static IReadOnlyList<ProgramSummary> Aggregate(ProcessTree tree, Func<ProcessKey, string?> pathOf) =>
        new ProgramAggregator(pathOf).Aggregate(tree);

    private static void AssertNothingIsLost(ProcessTree tree, IReadOnlyList<ProgramSummary> programs)
    {
        Assert.Equal(programs.Count, programs.Select(p => p.Id).Distinct().Count());
        Assert.Equal(tree.Count, programs.Sum(p => p.ProcessCount));
        Assert.Equal(tree.All.Sum(n => n.Own.PrivateBytes), programs.Sum(p => p.Total.PrivateBytes));
    }
}
