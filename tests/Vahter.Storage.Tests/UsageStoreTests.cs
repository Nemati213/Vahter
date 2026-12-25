using Vahter.Core.History;

namespace Vahter.Storage.Tests;

public sealed class UsageStoreTests : StoreFixture
{
    private static readonly UsageProgram Browser = new("CHROME", "Chrome", @"C:\Chrome\1\chrome.exe");
    private static readonly UsageProgram Service = new("SVC", "Служба", @"C:\svc.exe");

    // День хозяина начинается в 5 утра, в Москве это 2:00 по UTC
    private static readonly DateTime Monday = new(2026, 12, 21, 2, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Nothing_is_counted_at_first()
    {
        Assert.Equal(new UsageProgress(null, null), await Store.Usage.GetProgressAsync(Cancel));
        Assert.Equivalent(
            new UsageReport([], 0, default, default, default),
            await Store.Usage.ReadAsync(new TimeRange(Monday, Monday.AddDays(7)), 10, Cancel),
            strict: true);
    }

    [Fact]
    public async Task Additions_to_the_same_quarter_are_summed_exactly()
    {
        var odd = TimeSpan.FromTicks(1_234_567);
        for (var i = 0; i < 7; i++)
            await AddAsync(Quarter(Monday, odd, Of(Browser, odd, active: odd), Of(Service, odd)));

        var report = await Store.Usage.ReadAsync(new TimeRange(Monday, Monday.AddDays(1)), 10, Cancel);

        Assert.Equivalent(
            new UsageReport(
                [new UsageRow(Browser, odd * 7, odd * 7, true), new UsageRow(Service, odd * 7, default, false)],
                0,
                odd * 7,
                odd * 7,
                odd * 7),
            report,
            strict: true);
    }

    [Fact]
    public async Task Week_is_the_sum_of_its_days()
    {
        var quarters = Enumerable.Range(-4, (7 * 96) + 8)
            .Select(i => Quarter(Monday.AddMinutes(15 * i), TimeSpan.FromTicks(i + 100), Of(Browser, TimeSpan.FromTicks((i * 3) + 100))))
            .ToArray();
        await AddAsync(quarters);

        var week = await Store.Usage.ReadAsync(new TimeRange(Monday, Monday.AddDays(7)), 10, Cancel);
        var days = new List<UsageReport>();
        for (var day = Monday; day < Monday.AddDays(7); day = day.AddDays(1))
            days.Add(await Store.Usage.ReadAsync(new TimeRange(day, day.AddDays(1)), 10, Cancel));

        var expected = quarters[4..^4];
        Assert.Equal(expected.Sum(x => x.RunKnown.Ticks), week.RunKnown.Ticks);
        Assert.Equal(expected.Sum(x => x.Programs[0].Running.Ticks), Assert.Single(week.Rows).Running.Ticks);
        Assert.Equal(week.RunKnown.Ticks, days.Sum(x => x.RunKnown.Ticks));
        Assert.Equal(week.Rows[0].Running.Ticks, days.Sum(x => x.Rows[0].Running.Ticks));
    }

    [Fact]
    public async Task Rows_are_sorted_cut_and_remember_a_window_seen_before()
    {
        var minute = TimeSpan.FromMinutes(1);
        await AddAsync(Quarter(Monday, minute, Of(Service, minute, active: minute)));
        var today = Monday.AddDays(1);
        await AddAsync(Quarter(
            today,
            minute,
            Of(Service, 9 * minute),
            Of(Browser, 2 * minute, active: minute),
            Of(new UsageProgram("B", "b", "b"), 5 * minute),
            Of(new UsageProgram("A", "a", "a"), 5 * minute)));

        var report = await Store.Usage.ReadAsync(new TimeRange(today, today.AddDays(1)), 3, Cancel);

        Assert.Equal(["CHROME", "SVC", "A"], report.Rows.Select(x => x.Program.Key));
        Assert.Equal([true, true, false], report.Rows.Select(x => x.SeenActive));
        Assert.Equal(1, report.Omitted);
    }

    [Fact]
    public async Task Updated_program_is_still_the_same_row()
    {
        var updated = Browser with { Path = @"C:\Chrome\2\chrome.exe", Name = "Google Chrome" };
        await AddAsync(Quarter(Monday, default, Of(Browser, TimeSpan.FromMinutes(1))));
        await AddAsync(Quarter(Monday.AddHours(1), default, Of(updated, TimeSpan.FromMinutes(2))));

        var row = Assert.Single((await Store.Usage.ReadAsync(new TimeRange(Monday, Monday.AddDays(1)), 10, Cancel)).Rows);

        Assert.Equal(updated, row.Program);
        Assert.Equal(TimeSpan.FromMinutes(3), row.Running);
    }

    [Fact]
    public async Task Failed_addition_changes_neither_time_nor_progress()
    {
        var before = new UsageProgress(Monday.AddTicks(1), Monday.AddTicks(2));
        await Store.Usage.AddAsync([], before, Cancel);
        var addition = Quarter(Monday, TimeSpan.FromMinutes(1), Of(Browser, TimeSpan.FromMinutes(1)));
        var after = new UsageProgress(Monday.AddMinutes(1), null);

        using (var other = Connect())
        using (other.BeginTransaction())
            await Assert.ThrowsAsync<IOException>(() => Store.Usage.AddAsync([addition], after, Cancel));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Store.Usage.AddAsync([addition, addition with { StartUtc = Monday.AddMinutes(1) }], after, Cancel));

        await ReopenAsync();
        Assert.Equal(before, await Store.Usage.GetProgressAsync(Cancel));
        Assert.Empty((await Store.Usage.ReadAsync(new TimeRange(Monday, Monday.AddDays(1)), 10, Cancel)).Rows);

        await Store.Usage.AddAsync([addition], after, Cancel);
        Assert.Equal(after, await Store.Usage.GetProgressAsync(Cancel));
    }

    private static ProgramTime Of(UsageProgram program, TimeSpan running, TimeSpan active = default) => new(program, running, active);

    private static UsageQuarter Quarter(DateTime start, TimeSpan known, params ProgramTime[] programs) =>
        new(start, programs, known, known, known);

    private Task AddAsync(params UsageQuarter[] quarters) =>
        Store.Usage.AddAsync(quarters, new UsageProgress(null, null), Cancel);
}
