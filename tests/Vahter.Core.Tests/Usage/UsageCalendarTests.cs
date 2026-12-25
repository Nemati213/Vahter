using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Usage;

public sealed class UsageCalendarTests
{
    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time");
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
    private static readonly DateOnly Monday = new(2026, 12, 21);

    [Fact]
    public void Night_belongs_to_the_day_before()
    {
        // 5:00 в Москве это 2:00 по UTC
        var start = new DateTime(2026, 12, 22, 2, 0, 0, DateTimeKind.Utc);

        Assert.Equal(Monday, UsageCalendar.DayOf(start.AddTicks(-1), Moscow));
        Assert.Equal(Monday.AddDays(1), UsageCalendar.DayOf(start, Moscow));
        Assert.Equal(start, UsageCalendar.Day(Monday, Moscow).ToUtc);
        Assert.Equal(DateTimeKind.Utc, UsageCalendar.Day(Monday, Moscow).FromUtc.Kind);
    }

    [Fact]
    public void Week_starts_on_monday_and_is_made_of_its_days()
    {
        for (var i = 0; i < 7; i++)
            Assert.Equal(Monday, UsageCalendar.WeekOf(Monday.AddDays(i)));
        Assert.Equal(Monday.AddDays(7), UsageCalendar.WeekOf(Monday.AddDays(7)));

        var week = UsageCalendar.Week(Monday.AddDays(3), Berlin);
        var next = week.FromUtc;
        for (var i = 0; i < 7; i++)
        {
            var day = UsageCalendar.Day(Monday.AddDays(i), Berlin);
            Assert.Equal(next, day.FromUtc);
            next = day.ToUtc;
        }

        Assert.Equal(week.ToUtc, next);
    }

    [Theory]
    [InlineData(2026, 3, 28, 23)]
    [InlineData(2026, 3, 29, 24)]
    [InlineData(2026, 10, 24, 25)]
    [InlineData(2026, 10, 25, 24)]
    public void Day_of_the_clock_change_is_shorter_or_longer(int year, int month, int day, int hours) =>
        Assert.Equal(TimeSpan.FromHours(hours), UsageCalendar.Day(new DateOnly(year, month, day), Berlin).Duration);

    [Fact]
    public void Day_starts_even_if_five_in_the_morning_never_came()
    {
        // Часы переводят с 4:30 на 5:30
        var change = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 4, 30, 0), 6, 10);
        var back = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 5, 30, 0), 9, 10);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), change, back);
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.Zero, "test", "test", "test", [rule]);
        var day = new DateOnly(2026, 6, 10);

        Assert.Equal(new DateTime(2026, 6, 10, 4, 30, 0, DateTimeKind.Utc), UsageCalendar.Day(day, zone).FromUtc);
        AssertEveryQuarterFindsItsDay(zone, new DateOnly(2026, 6, 8));
        AssertEveryQuarterFindsItsDay(zone, new DateOnly(2026, 9, 8));
    }

    [Fact]
    public void Every_moment_belongs_to_the_day_that_contains_it()
    {
        AssertEveryQuarterFindsItsDay(Berlin, new DateOnly(2026, 3, 27));
        AssertEveryQuarterFindsItsDay(Berlin, new DateOnly(2026, 10, 23));
        AssertEveryQuarterFindsItsDay(TimeZoneInfo.FindSystemTimeZoneById("Nepal Standard Time"), Monday);
    }

    private static void AssertEveryQuarterFindsItsDay(TimeZoneInfo zone, DateOnly first)
    {
        for (var day = first; day < first.AddDays(5); day = day.AddDays(1))
        {
            var range = UsageCalendar.Day(day, zone);
            for (var time = range.FromUtc; time < range.ToUtc; time = time.AddMinutes(15))
            {
                Assert.Equal(0, time.Ticks % TimeSpan.FromMinutes(15).Ticks);
                Assert.Equal(day, UsageCalendar.DayOf(time, zone));
            }
        }
    }
}
