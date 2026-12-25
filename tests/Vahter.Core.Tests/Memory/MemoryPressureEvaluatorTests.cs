using Vahter.Core.Memory;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.Core.Tests.Memory;

public sealed class MemoryPressureEvaluatorTests
{
    private const double Gigabyte = 1L << 30;

    private readonly ManualTime _time = new();

    [Fact]
    public void Level_is_left_only_above_the_margin()
    {
        var evaluator = Evaluator();
        PressureLevel At(long free) => evaluator.Evaluate(new MemoryStatus(100, free, 0, 100), []).Physical;

        Assert.Equal(PressureLevel.Normal, At(10));
        Assert.Equal(PressureLevel.Low, At(9));
        Assert.Equal(PressureLevel.Low, At(12));
        Assert.Equal(PressureLevel.Normal, At(13));
        Assert.Equal(PressureLevel.Normal, At(12));
        Assert.Equal(PressureLevel.Critical, At(4));
        Assert.Equal(PressureLevel.Critical, At(7));
        Assert.Equal(PressureLevel.Low, At(8));
    }

    [Theory]
    [InlineData(8, 0.81, PressureLevel.Normal)]
    [InlineData(8, 0.79, PressureLevel.Low)]
    [InlineData(8, 0.39, PressureLevel.Critical)]
    [InlineData(16, 1.61, PressureLevel.Normal)]
    [InlineData(16, 1.59, PressureLevel.Low)]
    [InlineData(16, 0.79, PressureLevel.Critical)]
    [InlineData(64, 2.01, PressureLevel.Normal)]
    [InlineData(64, 1.99, PressureLevel.Low)]
    [InlineData(64, 0.99, PressureLevel.Critical)]
    public void Physical_threshold_is_the_smaller_of_share_and_size(double total, double free, PressureLevel expected)
    {
        var pressure = Evaluator().Evaluate(Status(total, free, 100, 100), []);

        Assert.Equal(expected, pressure.Physical);
        Assert.Equal(PressureLevel.Normal, pressure.Commit);
    }

    [Theory]
    [InlineData(8, 0.81, PressureLevel.Normal)]
    [InlineData(8, 0.79, PressureLevel.Low)]
    [InlineData(8, 0.39, PressureLevel.Critical)]
    [InlineData(16, 1.61, PressureLevel.Normal)]
    [InlineData(16, 1.59, PressureLevel.Low)]
    [InlineData(16, 0.79, PressureLevel.Critical)]
    [InlineData(64, 4.01, PressureLevel.Normal)]
    [InlineData(64, 3.99, PressureLevel.Low)]
    [InlineData(64, 1.99, PressureLevel.Critical)]
    public void Commit_threshold_is_the_smaller_of_share_and_size(double limit, double free, PressureLevel expected)
    {
        var evaluator = Evaluator();
        evaluator.Evaluate(Status(100, 100, limit, free), []);
        _time.Advance(10);
        var pressure = evaluator.Evaluate(Status(100, 100, limit, free), []);

        Assert.Equal(expected, pressure.Commit);
        Assert.Equal(PressureLevel.Normal, pressure.Physical);
    }

    [Theory]
    [InlineData(2.59, PressureLevel.Low)]
    [InlineData(2.61, PressureLevel.Normal)]
    public void Margin_shrinks_together_with_the_capped_threshold(double free, PressureLevel expected)
    {
        var evaluator = Evaluator();
        evaluator.Evaluate(Status(64, 1.9, 100, 100), []);

        Assert.Equal(expected, evaluator.Evaluate(Status(64, free, 100, 100), []).Physical);
    }

    [Fact]
    public void Low_commit_is_reported_only_when_it_lasts()
    {
        var evaluator = Evaluator();
        PressureLevel After(double seconds, long free)
        {
            _time.Advance(seconds);
            return evaluator.Evaluate(new MemoryStatus(100, 100, 100 - free, 100), []).Commit;
        }

        Assert.Equal(PressureLevel.Normal, After(0, 9));
        Assert.Equal(PressureLevel.Normal, After(9, 9));

        // Windows увеличила файл подкачки: отсчёт начинается заново
        Assert.Equal(PressureLevel.Normal, After(0.5, 50));
        Assert.Equal(PressureLevel.Normal, After(1, 9));
        Assert.Equal(PressureLevel.Normal, After(9, 9));
        Assert.Equal(PressureLevel.Low, After(1, 9));
    }

    [Fact]
    public void Critical_commit_does_not_wait_and_softens_without_a_gap()
    {
        var evaluator = Evaluator();

        Assert.Equal(PressureLevel.Critical, evaluator.Evaluate(new MemoryStatus(100, 100, 96, 100), []).Commit);
        Assert.Equal(PressureLevel.Low, evaluator.Evaluate(new MemoryStatus(100, 100, 91, 100), []).Commit);
        Assert.Equal(PressureLevel.Normal, evaluator.Evaluate(new MemoryStatus(100, 100, 50, 100), []).Commit);
    }

    [Theory]
    [InlineData(4, 50, PressureLevel.Critical, PressureLevel.Normal, MemoryShortage.Physical)]
    [InlineData(50, 4, PressureLevel.Normal, PressureLevel.Critical, MemoryShortage.Commit)]
    [InlineData(4, 9, PressureLevel.Critical, PressureLevel.Low, MemoryShortage.Physical)]
    [InlineData(9, 4, PressureLevel.Low, PressureLevel.Critical, MemoryShortage.Commit)]
    [InlineData(4, 4, PressureLevel.Critical, PressureLevel.Critical, MemoryShortage.Commit)]
    [InlineData(9, 9, PressureLevel.Low, PressureLevel.Low, MemoryShortage.Commit)]
    public void Levels_are_separate_and_culprits_follow_the_worse_one(
        long freePhysical, long freeCommit, PressureLevel physical, PressureLevel commit, MemoryShortage main)
    {
        ProgramSummary[] programs = [.. Enumerable.Range(1, 7).Select(i => Program($"{i}.exe", i, 100 - i))];
        var status = new MemoryStatus(100, freePhysical, 100 - freeCommit, 100);
        var evaluator = Evaluator();
        evaluator.Evaluate(status, programs);
        _time.Advance(10);
        var pressure = evaluator.Evaluate(status, programs);

        Assert.Equal((physical, commit, main), (pressure.Physical, pressure.Commit, pressure.Main));
        Assert.Equal(physical > commit ? physical : commit, pressure.Level);
        long[] expected = main == MemoryShortage.Physical ? [99, 98, 97, 96, 95] : [7, 6, 5, 4, 3];
        Assert.Equal(expected, pressure.Culprits.Select(c => c.Bytes));
    }

    [Fact]
    public void Kernel_is_never_a_culprit()
    {
        ProgramSummary[] programs =
        [
            Program("Memory Compression", 1, 900), Program("Registry", 1, 800), Program("Secure System", 1, 700),
            Program("vmmemWSL", 1, 600), Program("chrome.exe", 1, 500),
        ];

        var pressure = Evaluator().Evaluate(new MemoryStatus(100, 1, 0, 100), programs);

        Assert.Equal(["vmmemWSL", "chrome.exe"], pressure.Culprits.Select(c => c.Program.ImageName));
    }

    [Fact]
    public void Empty_status_is_not_a_shortage()
    {
        Assert.Equal(MemoryPressure.None, new MemoryPressureEvaluator().Evaluate(default, []));
    }

    private static MemoryStatus Status(double physical, double freePhysical, double limit, double freeCommit) => new(
        (long)(physical * Gigabyte), (long)(freePhysical * Gigabyte), (long)((limit - freeCommit) * Gigabyte), (long)(limit * Gigabyte));

    private static ProgramSummary Program(string name, long privateBytes, long workingSet) => new()
    {
        // Id намеренно не похож на имя: смотреть надо на имя
        Id = $"id:{name}",
        ImageName = name,
        Roots = [],
        ProcessCount = 1,
        Total = new ProcessMetrics(0, 0, privateBytes, workingSet, false),
    };

    private MemoryPressureEvaluator Evaluator() => new(_time, new MemoryPressureThresholds());

    private sealed class ManualTime : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds).Ticks;
    }
}
