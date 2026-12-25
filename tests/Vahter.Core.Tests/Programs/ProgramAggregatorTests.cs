using Vahter.Core.Programs;
using static Vahter.Core.Tests.Tree.Samples;

namespace Vahter.Core.Tests.Programs;

public sealed class ProgramAggregatorTests
{
    [Fact]
    public void Launcher_children_are_separate_programs_and_same_names_merge()
    {
        var tree = Builder().Build(null, Snapshot(
            1,
            Process(10, 0, 1, "explorer.exe", bytes: 1),
            Process(20, 10, 3, "chrome.exe", bytes: 10),
            Process(21, 20, 4, "chrome.exe", bytes: 20),
            Process(30, 99, 2, "Chrome.exe", bytes: 30),
            Process(40, 10, 5, "cmd.exe", bytes: 2),
            Process(41, 40, 6, "node.exe", bytes: 3)));

        var programs = new ProgramAggregator().Aggregate(tree);

        Assert.Equal(["chrome.exe", "cmd.exe", "explorer.exe"], programs.Select(p => p.Id));
        Assert.Equal([30, 20], programs[0].Roots.Select(k => k.Pid));
        Assert.Equal(3, programs[0].ProcessCount);
        Assert.Equal(1, programs[2].ProcessCount);
        Assert.Equal(tree.Count, programs.Sum(p => p.ProcessCount));
        Assert.Equal(tree.All.Sum(n => n.Own.PrivateBytes), programs.Sum(p => p.Total.PrivateBytes));
    }
}
