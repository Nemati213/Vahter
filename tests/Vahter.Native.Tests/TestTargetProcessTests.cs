using System.Diagnostics;
using Vahter.Core.Processes;

namespace Vahter.Native.Tests;

public sealed class TestTargetProcessTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public void Dispose_closes_started_process_and_all_its_descendants()
    {
        IReadOnlyList<ProcessKey> all;
        using (var target = TestTargetProcess.Start("--children", "2", "--depth", "2"))
        {
            all = [target.Key, .. target.Descendants];

            // 2 ребёнка и 4 внука
            Assert.Equal(6, target.Descendants.Count);
            Assert.Equal(7, all.Distinct().Count());
            Assert.All(all, key => Assert.True(TestTargetProcess.IsAlive(key)));
        }

        Assert.All(all, key => Assert.False(TestTargetProcess.IsAlive(key)));
    }

    [Fact]
    public void Same_pid_with_other_creation_time_is_not_the_same_process()
    {
        using var target = TestTargetProcess.Start();

        Assert.True(TestTargetProcess.IsAlive(target.Key));
        Assert.False(TestTargetProcess.IsAlive(target.Key with { CreateTime = target.CreateTime - 1 }));
    }

    [Fact]
    public void Ticks_grow_and_requested_memory_is_really_taken()
    {
        using var target = TestTargetProcess.Start("--ticks", "--memory", "48");

        var seen = target.LastTick;
        Assert.True(SpinWait.SpinUntil(() => target.LastTick > seen + 3, Patience));

        using var process = Process.GetProcessById(target.Pid);
        Assert.True(process.PrivateMemorySize64 >= 48L * 1024 * 1024);
    }

    [Fact]
    public void Whole_tree_exits_by_itself_when_lifetime_ends()
    {
        using var target = TestTargetProcess.Start("--children", "1", "--lifetime", "10");

        Assert.True(target.WaitForExit(Patience));
        var child = Assert.Single(target.Descendants);
        Assert.True(SpinWait.SpinUntil(() => !TestTargetProcess.IsAlive(child), Patience));
    }

    [Fact]
    public void Wrong_arguments_are_reported_instead_of_hanging()
    {
        var error = Assert.Throws<InvalidOperationException>(() => TestTargetProcess.Start("--children", "100"));

        Assert.Contains("--children", error.Message, StringComparison.Ordinal);
    }
}
