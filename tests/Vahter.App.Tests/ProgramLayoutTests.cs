using Vahter.App.Lists;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.App.Tests;

public sealed class ProgramLayoutTests
{
    // 77 запущен из cmd.exe с PID 30, поэтому он часть этой программы
    private static readonly ProcessTree Processes = Tree.Of(
        (20, 0, "cmd.exe", 1), (30, 0, "cmd.exe", 1), (77, 30, "tool.exe", 1), (40, 0, "game.exe", 1));

    [Fact]
    public void Order_is_held_under_the_cursor_and_smoothed_without_it()
    {
        var layout = new ProgramLayout(_ => null, (_, _) => false);
        var query = new ProgramQuery("", new SortOrder(SortColumn.Cpu, Descending: true), HoldOrder: false);
        Assert.Equal([20, 30, 40], Pids(layout.Build(Programs(50, 40, 0), Processes, query)));

        // Всплеск на один кадр: без удержания он ещё и сглажен
        var spike = Programs(50, 40, 100);
        Assert.Equal([20, 30, 40], Pids(layout.Build(spike, Processes, query with { HoldOrder = true })));
        Assert.Equal([20, 30, 40], Pids(layout.Build(spike, Processes, query)));
        Assert.Equal([40, 20, 30], Pids(layout.Build(Programs(50, 40, 100), Processes, query)));
    }

    [Theory]
    [InlineData("GAME", 40)]
    [InlineData(@"apps\30", 30)]
    [InlineData("20", 20)]
    [InlineData("77", 30)]
    public void Search_looks_at_name_path_and_pid(string text, int expected)
    {
        var query = new ProgramQuery(text, new SortOrder(SortColumn.Name, Descending: false), HoldOrder: false);

        Assert.Equal([expected], Pids(new ProgramLayout(key => $@"C:\Apps\{key.Pid}", (_, _) => false).Build(Programs(1, 1, 1), Processes, query)));
    }

    private static IEnumerable<int> Pids(IReadOnlyList<ProgramData> rows) => rows.Select(row => row.Program.Roots[0].Pid);

    private static List<ProgramSummary> Programs(double first, double second, double third) =>
        [Program(20, "cmd.exe", first), Program(30, "cmd.exe", second), Program(40, "game.exe", third)];

    private static ProgramSummary Program(int pid, string name, double cpu) => new()
    {
        Id = $"{name}{pid}",
        ImageName = name,
        Roots = [Tree.Key(pid)],
        ProcessCount = 1,
        Total = new ProcessMetrics(cpu, 0, 0, 0, HasRates: true),
    };
}
