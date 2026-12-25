using Vahter.Core.Memory;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.Core.Tests.Memory;

public sealed class MemoryPressureEvaluatorTests
{
    [Fact]
    public void Level_is_left_only_above_the_margin()
    {
        var evaluator = new MemoryPressureEvaluator();
        PressureLevel At(long free) => evaluator.Evaluate(new MemoryStatus(100, free, 0, 100), []).Level;

        Assert.Equal(PressureLevel.Normal, At(10));
        Assert.Equal(PressureLevel.Low, At(9));
        Assert.Equal(PressureLevel.Low, At(12));
        Assert.Equal(PressureLevel.Normal, At(13));
        Assert.Equal(PressureLevel.Normal, At(12));
        Assert.Equal(PressureLevel.Critical, At(4));
        Assert.Equal(PressureLevel.Critical, At(7));
        Assert.Equal(PressureLevel.Low, At(8));
    }

    [Fact]
    public void Culprits_follow_the_kind_of_shortage()
    {
        ProgramSummary[] programs = [.. Enumerable.Range(1, 7).Select(i => new ProgramSummary
        {
            Id = $"{i}.exe",
            ImageName = $"{i}.exe",
            Roots = [],
            ProcessCount = 1,
            Total = new ProcessMetrics(0, 0, i, 100 - i, false),
        })];

        var physical = new MemoryPressureEvaluator().Evaluate(new MemoryStatus(100, 1, 0, 100), programs);
        var commit = new MemoryPressureEvaluator().Evaluate(new MemoryStatus(100, 50, 99, 100), programs);

        Assert.Equal(MemoryShortage.Physical, physical.Shortage);
        Assert.Equal([99L, 98, 97, 96, 95], physical.Culprits.Select(c => c.Bytes));
        Assert.Equal(MemoryShortage.Commit, commit.Shortage);
        Assert.Equal([7L, 6, 5, 4, 3], commit.Culprits.Select(c => c.Bytes));
    }

    [Fact]
    public void Empty_status_is_not_a_shortage()
    {
        Assert.Equal(MemoryPressure.None, new MemoryPressureEvaluator().Evaluate(default, []));
    }
}
