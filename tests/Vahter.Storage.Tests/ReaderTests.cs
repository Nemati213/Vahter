using Vahter.Core.History;

namespace Vahter.Storage.Tests;

public sealed class ReaderTests : StoreFixture
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeRange Hour = new(Noon, Noon.AddHours(1));

    [Fact]
    public async Task Top_sums_the_period_and_sorts_by_what_was_asked()
    {
        Work(Noon, Minute, Load(1, cpu: 3, megabytes: 1, kilobytes: 5), Load(2, cpu: 1, megabytes: 9, kilobytes: 1));
        Work(Noon + Minute, Minute, Load(1, cpu: 1, megabytes: 2), Load(3, cpu: 1, megabytes: 1, kilobytes: 50));
        Assert.True(Store.Flush());

        var cpu = (await Store.Reader.GetTopAsync(Hour, LoadKind.Cpu, 10, Cancel)).Rows;
        Assert.Equal([1, 2, 3], cpu.Select(x => x.Key.Pid));
        Assert.Equal(
            new ConsumerRow(Key(1), "p1.exe", @"C:\Apps\p1.exe", TimeSpan.FromSeconds(24), 2 << 20, 1 << 20, 60 * 1024, 0),
            cpu[0]);
        Assert.Equal([2, 1], (await Store.Reader.GetTopAsync(Hour, LoadKind.Memory, 2, Cancel)).Rows.Select(x => x.Key.Pid));
        Assert.Equal(3, Assert.Single((await Store.Reader.GetTopAsync(Hour, LoadKind.Io, 1, Cancel)).Rows).Key.Pid);

        var second = new TimeRange(Noon + Minute, Noon + Minute + Minute);
        Assert.Equal([1, 3], (await Store.Reader.GetTopAsync(second, LoadKind.Cpu, 10, Cancel)).Rows.Select(x => x.Key.Pid));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(24, 60)]
    [InlineData(24 * 7, 3600)]
    [InlineData(24 * 180, 3 * 3600)]
    public async Task Any_period_gives_the_same_total_and_not_too_many_points(int hours, int step)
    {
        Work(Noon, TimeSpan.FromMinutes(50), Load(1, cpu: 4, kilobytes: 3));
        Assert.True(Store.Flush());
        var range = new TimeRange(Hour.ToUtc.AddHours(-hours), Hour.ToUtc);

        var history = await Store.Reader.GetProcessAsync(Key(1), range, 2000, Cancel);
        var row = Assert.Single((await Store.Reader.GetTopAsync(range, LoadKind.Cpu, 10, Cancel)).Rows);

        Assert.Equal(TimeSpan.FromSeconds(step), history.Step);
        Assert.InRange(history.Points.Count, 1, 2000);
        Assert.All(history.Points, x => Assert.Equal(4, x.CpuPercent, 3));
        Assert.All(history.Points, x => Assert.Equal(8, x.PeakCpuPercent));
        Assert.Equal(600 * 3 * 1024, history.Points.Sum(x => x.ReadBytes));
        Assert.Equal(TimeSpan.FromMilliseconds(600 * 2000), row.CpuTime);
    }

    [Fact]
    public async Task Few_points_make_a_wide_step()
    {
        for (var hour = 0; hour < 10; hour++)
            Store.Writer.Enqueue(Batch(Noon.AddHours(hour), Load(1)));
        Assert.True(Store.Flush());

        var history = await Store.Reader.GetProcessAsync(Key(1), new TimeRange(Noon, Noon.AddHours(10)), 3, Cancel);

        Assert.Equal(TimeSpan.FromHours(4), history.Step);
        Assert.Equal([Noon, Noon.AddHours(4), Noon.AddHours(8)], history.Points.Select(x => x.FromUtc));
    }

    [Fact]
    public async Task Uneven_timer_does_not_make_holes_or_spikes()
    {
        // Каждый замер опаздывает на 40 мс, и пятисекундная сетка с ним расходится
        for (var i = 0; i < 300; i++)
            Store.Writer.Enqueue(Batch(Noon.AddMilliseconds(4990 + (i * 5040)), Load(1, cpu: 2)));
        Assert.True(Store.Flush());

        var points = (await Store.Reader.GetProcessAsync(Key(1), Hour, 2000, Cancel)).Points;

        Assert.Equal(300, points.Count);
        Assert.All(points, x => Assert.Equal(2, x.CpuPercent, 3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    public async Task Average_load_does_not_count_the_time_without_data(int startMinute)
    {
        // Минута работы, сорок минут сна, минута работы. Час ещё не кончился
        Work(Noon, Minute, Load(1, cpu: 50));
        Work(Noon + (41 * Minute), Minute, Load(1, cpu: 50));
        await Store.Writer.RecordGapAsync(Gap(1, 30, GapReason.Away), Cancel);
        await Store.Writer.RecordGapAsync(Gap(20, 41, GapReason.NotRunning), Cancel);
        await Store.Writer.RecordGapAsync(Gap(0, 42, GapReason.EventsLost), Cancel);
        Assert.True(Store.Flush());

        var week = new TimeRange(Noon.AddMinutes(startMinute), Noon.AddDays(7));
        var point = Assert.Single((await Store.Reader.GetProcessAsync(Key(1), week, 2000, Cancel)).Points);

        Assert.Equal(50, point.CpuPercent, 3);
    }

    [Fact]
    public async Task Gaps_are_clipped_and_the_time_before_history_is_a_gap()
    {
        Work(Noon.AddMinutes(10), Minute, Load(1));
        await Store.Writer.RecordGapAsync(Gap(50, 500, GapReason.Away), Cancel);
        await Store.Writer.RecordGapAsync(Gap(20, 30, GapReason.WriteFailed), Cancel);
        await Store.Writer.RecordGapAsync(Gap(-20, -10, GapReason.Away), Cancel);
        Assert.True(Store.Flush());

        HistoryGap[] expected = [Gap(0, 10, GapReason.NotRunning), Gap(20, 30, GapReason.WriteFailed), Gap(50, 60, GapReason.Away)];
        Assert.Equal(expected, (await Store.Reader.GetTopAsync(Hour, LoadKind.Cpu, 10, Cancel)).Gaps);
        Assert.Equal(expected, (await Store.Reader.GetProcessAsync(Key(1), Hour, 2000, Cancel)).Gaps);
    }

    [Fact]
    public async Task Empty_history_is_one_big_gap()
    {
        var top = await Store.Reader.GetTopAsync(Hour, LoadKind.Cpu, 10, Cancel);

        Assert.Empty(top.Rows);
        Assert.Equal(new HistoryGap(Hour, GapReason.NotRunning), Assert.Single(top.Gaps));
        Assert.Empty((await Store.Reader.GetProcessAsync(Key(1), Hour, 10, Cancel)).Points);
    }

    [Fact]
    public async Task Hundreds_of_short_naps_merge_into_a_readable_list()
    {
        Work(Noon, TimeSpan.FromSeconds(5), Load(1));
        Assert.True(Store.Flush());

        // Полчаса сна из кусков по 4 секунды и отдельный сон на две секунды
        for (var i = 0; i < 360; i++)
        {
            var from = Noon.AddMinutes(10).AddSeconds(i * 5);
            await Store.Writer.RecordGapAsync(new HistoryGap(new TimeRange(from, from.AddSeconds(4)), GapReason.Away), Cancel);
        }

        await Store.Writer.RecordGapAsync(
            new HistoryGap(new TimeRange(Noon.AddMinutes(50), Noon.AddMinutes(50).AddSeconds(2)), GapReason.Away), Cancel);

        var gap = Assert.Single((await Store.Reader.GetProcessAsync(Key(1), Hour, 2000, Cancel)).Gaps);

        Assert.Equal(new TimeRange(Noon.AddMinutes(10), Noon.AddMinutes(40).AddSeconds(-1)), gap.Range);
    }

    private static HistoryGap Gap(int fromMinute, int toMinute, GapReason reason) =>
        new(new TimeRange(Noon.AddMinutes(fromMinute), Noon.AddMinutes(toMinute)), reason);
}
