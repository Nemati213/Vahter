using Vahter.Core.Tree;
using static Vahter.Core.Tests.Tree.Samples;

namespace Vahter.Core.Tests.Tree;

public sealed class ProcessTreeBuilderTests
{
    [Fact]
    public void Younger_process_with_reused_pid_is_not_a_parent()
    {
        var tree = Builder().Build(null, Snapshot(1, Process(10, 0, 500), Process(20, 10, 100), Process(30, 99, 100)));

        Assert.Equal(ParentState.Exited, tree.Node(20).ParentState);
        Assert.Equal(ParentState.Exited, tree.Node(30).ParentState);
        Assert.Equal(ParentState.None, tree.Node(10).ParentState);
        Assert.Equal(3, tree.Roots.Count);
    }

    [Fact]
    public void System_is_the_parent_even_of_older_processes()
    {
        var tree = Builder().Build(null, Snapshot(1, Process(4, 0, 500, "System"), Process(100, 4, 100, "Registry")));

        Assert.Equal(4, tree.Node(100).Parent?.Key.Pid);
    }

    [Theory]
    [InlineData(10, 20, 10)]
    [InlineData(4, 20, 4)]
    [InlineData(10, 10, 10)]
    public void Broken_data_never_makes_a_cycle(int first, int parentOfFirst, int parentOfSecond)
    {
        ProcessTree tree = Builder().Build(
            null,
            Snapshot(1, Process(first, parentOfFirst, 100), Process(20, parentOfSecond, 100)));

        Assert.NotEmpty(tree.Roots);
        Assert.Equal(tree.Count, tree.Roots.Sum(r => r.SubtreeCount));
    }

    [Fact]
    public void Deep_chain_is_summed()
    {
        var chain = Enumerable.Range(1, 20_000).Select(i => Process(i + 10, i == 1 ? 0 : i + 9, i, bytes: 1)).ToArray();

        var root = Assert.Single(Builder().Build(null, Snapshot(1, chain)).Roots);

        Assert.Equal(20_000, root.SubtreeCount);
        Assert.Equal(20_000, root.Subtree.PrivateBytes);
    }

    [Fact]
    public void Rates_need_the_same_process_in_the_previous_snapshot()
    {
        var builder = Builder(cores: 2);
        var first = Snapshot(1, Process(10, 0, 100), Process(20, 0, 100), Process(30, 0, 100, cpu: 0));
        var second = Snapshot(
            2,
            Process(10, 0, 100, cpu: TimeSpan.TicksPerSecond),
            Process(20, 0, 900, cpu: TimeSpan.TicksPerSecond),
            Process(40, 0, 900, cpu: TimeSpan.TicksPerSecond));

        Assert.False(builder.Build(null, first).Node(10).Own.HasRates);
        var tree = builder.Build(first, second);

        Assert.Equal(50, tree.Node(10).Own.CpuPercent, 3);
        Assert.False(tree.Node(20).Own.HasRates);
        Assert.False(tree.Node(40).Own.HasRates);
        Assert.False(builder.Build(second, second).Node(10).Own.HasRates);
    }

    [Theory]
    [InlineData(0.0, 100)] // ни одно ядро не простаивало
    [InlineData(0.5, 75)]
    [InlineData(2.0, 0)]
    [InlineData(2.1, 0)] // счётчик и часы сняты не в один миг
    public void Load_of_the_machine_is_what_was_not_idle(double idleSeconds, double expected)
    {
        var builder = Builder(cores: 2);
        var first = Snapshot(1, Process(10, 0, 100)) with { IdleTime = 500 };
        var second = Snapshot(2, Process(10, 0, 100)) with { IdleTime = 500 + (long)(idleSeconds * TimeSpan.TicksPerSecond) };

        Assert.Equal(expected, builder.Build(first, second).CpuPercent!.Value, 3);
        Assert.Null(builder.Build(null, second).CpuPercent);
        Assert.Null(builder.Build(first with { IdleTime = null }, second).CpuPercent);
        Assert.Null(builder.Build(second, second).CpuPercent);
    }

    [Fact]
    public void Long_gap_is_averaged_over_the_whole_gap()
    {
        var tree = Builder().Build(
            Snapshot(0, Process(10, 0, 100)),
            Snapshot(3600, Process(10, 0, 100, cpu: 36 * TimeSpan.TicksPerSecond)));

        Assert.Equal(1, tree.Node(10).Own.CpuPercent, 3);
    }

    [Fact]
    public void Io_speed_counts_reads_and_writes_over_the_gap()
    {
        var tree = Builder().Build(
            Snapshot(1, Process(10, 0, 100) with { ReadBytes = 1000, WriteBytes = 500 }),
            Snapshot(3, Process(10, 0, 100) with { ReadBytes = 4000, WriteBytes = 1500 }));

        Assert.Equal(2000, tree.Node(10).Own.IoBytesPerSecond, 3);
        Assert.True(tree.Node(10).Own.HasRates);
    }

    [Fact]
    public void Io_counter_that_went_back_is_not_a_negative_speed()
    {
        var tree = Builder().Build(
            Snapshot(1, Process(10, 0, 100) with { ReadBytes = 4000 }),
            Snapshot(2, Process(10, 0, 100) with { ReadBytes = 1000 }));

        Assert.Equal(0, tree.Node(10).Own.IoBytesPerSecond);
    }

    [Fact]
    public void Io_history_of_a_new_process_is_not_a_speed()
    {
        // Второй получил PID завершившегося: его счётчики к прошлому кадру не относятся
        var tree = Builder().Build(
            Snapshot(1, Process(10, 0, 100)),
            Snapshot(2, Process(20, 0, 150) with { ReadBytes = 5000 }, Process(10, 0, 150) with { WriteBytes = 5000 }));

        Assert.All(tree.All, node => Assert.Equal((0d, false), (node.Own.IoBytesPerSecond, node.Own.HasRates)));
    }
}
