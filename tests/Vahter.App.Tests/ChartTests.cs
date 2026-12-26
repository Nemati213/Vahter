using Vahter.App.Charts;
using Vahter.Core.History;

namespace Vahter.App.Tests;

public sealed class ChartTests
{
    private const long Megabyte = 1L << 20;

    private static readonly DateTime Start = new(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(5);

    [Fact]
    public void Quiet_time_between_samples_is_zero_load()
    {
        var run = Assert.Single(Build(LoadKind.Cpu, [Point(0, cpu: 40), Point(60, cpu: 20)]).Runs);

        Assert.Equal(
            [new ChartStep(At(0), At(5), 40, 80), new ChartStep(At(5), At(60), 0, 0), new ChartStep(At(60), At(65), 20, 40)], run);
    }

    [Fact]
    public void Memory_stays_the_same_while_nobody_writes_about_it()
    {
        var run = Assert.Single(Build(LoadKind.Memory, [Point(0, megabytes: 300), Point(60, megabytes: 500)]).Runs);

        Assert.Equal([300 * Megabyte, 300 * Megabyte, 500 * Megabyte], run.Select(step => step.Main));
        Assert.Equal([150 * Megabyte, 150 * Megabyte, 250 * Megabyte], run.Select(step => step.Second));
    }

    [Fact]
    public void Late_timer_does_not_drop_the_line_to_zero()
    {
        var run = Assert.Single(Build(LoadKind.Cpu, [Point(0, cpu: 40), Point(6, cpu: 40), Point(10, cpu: 40)]).Runs);

        Assert.All(run, step => Assert.Equal(40, step.Main));
        Assert.Equal((At(0), At(15)), (run[0].FromUtc, run[^1].ToUtc));
    }

    [Fact]
    public void Sleep_breaks_the_line_instead_of_drawing_zero()
    {
        var sleep = Gap(20, 40, GapReason.Away);
        var chart = Build(LoadKind.Cpu, [Point(0, cpu: 40), Point(60, cpu: 20)], sleep);

        Assert.Equal([(At(0), At(20)), (At(40), At(65))], chart.Runs.Select(run => (run[0].FromUtc, run[^1].ToUtc)));
        Assert.Null(chart.StepAt(At(30)));
        Assert.Equal(sleep, chart.GapAt(At(30)));
        Assert.Null(chart.GapAt(At(40)));
    }

    [Fact]
    public void Nobody_knows_what_happened_to_memory_after_a_gap()
    {
        var chart = Build(LoadKind.Memory, [Point(0, megabytes: 300), Point(60, megabytes: 500)], Gap(20, 40, GapReason.NotRunning));

        Assert.Equal([(At(0), At(20)), (At(60), At(65))], chart.Runs.Select(run => (run[0].FromUtc, run[^1].ToUtc)));
    }

    [Fact]
    public void Overlapping_gaps_break_the_line_once()
    {
        var chart = Build(
            LoadKind.Cpu, [Point(0, cpu: 40), Point(60, cpu: 20)], Gap(10, 40, GapReason.NotRunning), Gap(20, 30, GapReason.Away));

        Assert.Equal([(At(0), At(10)), (At(40), At(65))], chart.Runs.Select(run => (run[0].FromUtc, run[^1].ToUtc)));
    }

    [Fact]
    public void Lost_events_are_marked_but_the_line_goes_on()
    {
        var chart = Build(LoadKind.Cpu, [Point(0, cpu: 40), Point(60, cpu: 20)], Gap(20, 40, GapReason.EventsLost));

        Assert.Single(chart.Runs);
        Assert.Equal(GapReason.EventsLost, chart.GapAt(At(30))?.Reason);
    }

    [Fact]
    public void Io_is_shown_per_second()
    {
        var run = Assert.Single(Build(LoadKind.Io, [Point(0, read: 50, written: 10)]).Runs);

        Assert.Equal(new ChartStep(At(0), At(5), 10, 2), Assert.Single(run));
    }

    [Fact]
    public void Line_does_not_leave_the_asked_range()
    {
        var hour = new ProcessHistory(TimeSpan.FromHours(1), [Point(-1800, cpu: 10), Point(1800, cpu: 30)], []);
        var range = new TimeRange(At(0), At(3600));
        var run = Assert.Single(ChartData.Build(hour, LoadKind.Cpu, range, [], TimeZoneInfo.Utc).Runs);

        Assert.Equal((range.FromUtc, range.ToUtc), (run[0].FromUtc, run[^1].ToUtc));
    }

    [Fact]
    public void Short_spike_survives_when_a_whole_day_is_squeezed()
    {
        var points = Enumerable.Range(0, 1440).Select(minute => Point(minute * 60, cpu: minute == 700 ? 50 : 5));
        var history = new ProcessHistory(TimeSpan.FromMinutes(1), [.. points], []);
        var chart = ChartData.Build(history, LoadKind.Cpu, new TimeRange(At(0), At(86400)), [], TimeZoneInfo.Utc);
        var run = Assert.Single(chart.Runs);

        Assert.InRange(run.Count, 300, ChartData.MaxSteps + 1);
        Assert.Equal(100, chart.Highest()?.Second);
        Assert.True(chart.Highest()?.FromUtc <= At(700 * 60) && chart.Highest()?.ToUtc > At(700 * 60));

        // Среднее по отрезкам осталось средним по суткам
        var average = run.Sum(step => step.Main * (step.ToUtc - step.FromUtc).TotalDays);
        Assert.Equal(5 + (45.0 / 1440), average, 6);
        Assert.All(run.Zip(run.Skip(1)), pair => Assert.Equal(pair.First.ToUtc, pair.Second.FromUtc));
    }

    [Fact]
    public void Nothing_recorded_is_an_empty_chart()
    {
        var chart = Build(LoadKind.Memory, []);

        Assert.Empty(chart.Runs);
        Assert.Null(chart.Highest());
        Assert.True(chart.Top > 0);
    }

    [Theory]
    [InlineData(0.3, LoadKind.Cpu, 10)]
    [InlineData(20, LoadKind.Cpu, 20)]
    [InlineData(51, LoadKind.Cpu, 100)]
    [InlineData(17.0 * Megabyte, LoadKind.Memory, 24.0 * Megabyte)]
    [InlineData(2900.0 * Megabyte, LoadKind.Memory, 3072.0 * Megabyte)]
    [InlineData(0, LoadKind.Io, 128.0 * 1024)]
    public void Scale_ends_with_a_round_number(double highest, LoadKind kind, double expected) =>
        Assert.Equal(expected, ChartScale.Top(highest, kind));

    [Fact]
    public void Time_marks_stand_on_round_local_hours()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromMinutes(330), "test", "test");
        var ticks = ChartScale.TimeTicks(new TimeRange(At(0), At(86400)), 12, zone);

        Assert.InRange(ticks.Count, 6, 13);
        Assert.All(ticks, tick => Assert.Equal(0, TimeZoneInfo.ConvertTimeFromUtc(tick, zone).TimeOfDay.TotalMinutes % 120));
    }

    [Fact]
    public void Clock_change_does_not_break_time_marks()
    {
        // 29 марта 2026 в Берлине после 01:59 сразу 03:00
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var from = new DateTime(2026, 3, 28, 12, 0, 0, DateTimeKind.Utc);
        var ticks = ChartScale.TimeTicks(new TimeRange(from, from.AddDays(1)), 24, zone);

        Assert.DoesNotContain(ticks, tick => TimeZoneInfo.ConvertTimeFromUtc(tick, zone) == new DateTime(2026, 3, 29, 2, 0, 0));
        Assert.Contains(ticks, tick => TimeZoneInfo.ConvertTimeFromUtc(tick, zone) == new DateTime(2026, 3, 29, 3, 0, 0));
    }

    [Fact]
    public void Times_are_written_for_a_person()
    {
        var now = new DateTime(2026, 12, 26, 14, 5, 0);

        Assert.Equal("09:30", Format.Moment(now.Date.AddHours(9.5), now));
        Assert.Equal("25 декабря, 09:30", Format.Moment(now.Date.AddHours(-14.5), now));
        Assert.Equal("сегодня, 13:05–14:05", Format.Period(now.AddHours(-1), now, now));
        Assert.Equal("25 декабря, 14:05 – сегодня, 14:05", Format.Period(now.AddDays(-1), now, now));
        Assert.Equal("0,4 с", Format.Duration(TimeSpan.FromSeconds(0.4)));
        Assert.Equal("12 мин 05 с", Format.Duration(TimeSpan.FromSeconds(725)));
        Assert.Equal("26 ч 03 мин", Format.Duration(new TimeSpan(26, 3, 0)));
        Assert.Equal("1,5 ГБ", Format.Axis(1536.0 * Megabyte, LoadKind.Memory));
    }

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    private static HistoryGap Gap(double from, double to, GapReason reason) => new(new TimeRange(At(from), At(to)), reason);

    private static HistoryPoint Point(double at, double cpu = 0, long megabytes = 0, long read = 0, long written = 0) =>
        new(At(at), cpu, cpu * 2, megabytes * Megabyte, megabytes * Megabyte / 2, read, written);

    private static ChartData Build(LoadKind kind, HistoryPoint[] points, params HistoryGap[] gaps) =>
        ChartData.Build(new ProcessHistory(Step, points, gaps), kind, new TimeRange(At(0), At(600)), [], TimeZoneInfo.Utc);
}
