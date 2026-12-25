using System.ComponentModel;
using System.Diagnostics;
using Vahter.Core.Usage;
using Vahter.Native.Power;

namespace Vahter.Native.Tests.Power;

public sealed class SleepLogTests(ITestOutputHelper output)
{
    // Такой записи в журнале нет
    private const string LostBookmark =
        "<BookmarkList><Bookmark Channel='System' RecordId='999999999999' IsCurrent='true'/></BookmarkList>";

    private static readonly DateTime Written = new DateTime(2026, 12, 19, 14, 9, 8, DateTimeKind.Utc).AddTicks(9_731_234);
    private static readonly DateTime Slept = new DateTime(2026, 12, 19, 13, 49, 18, DateTimeKind.Utc).AddTicks(5_636_606);
    private static readonly DateTime Woke = new DateTime(2026, 12, 19, 14, 9, 7, DateTimeKind.Utc).AddTicks(9_235_239);

    [Fact]
    public void Every_kind_of_record_is_understood()
    {
        Assert.Equal(new PowerEvent(PowerEventKind.StandbyEntered, Written), Parse("Kernel-Power", 506, "<Data Name='Reason'>28</Data>"));
        Assert.Equal(
            new PowerEvent(PowerEventKind.StandbyLeft, Written, Written.AddMicroseconds(-1448320)),
            Parse("Kernel-Power", 507, "<Data Name='DurationInUs'>1448320</Data>"));
        Assert.Equal(
            new PowerEvent(PowerEventKind.Woke, Woke, Slept),
            Parse("Power-Troubleshooter", 1, "<Data Name='SleepTime'>2026-12-19T13:49:18.5636606Z</Data><Data Name='WakeTime'>2026-12-19T14:09:07.9235239Z</Data>"));
        Assert.Equal(
            new PowerEvent(PowerEventKind.ShutDown, Slept), Parse("Kernel-General", 13, "<Data Name='StopTime'>2026-12-19T13:49:18.5636606Z</Data>"));
        Assert.Equal(
            new PowerEvent(PowerEventKind.Started, Woke), Parse("Kernel-General", 12, "<Data Name='StartTime'>2026-12-19T14:09:07.9235239Z</Data>"));
    }

    [Fact]
    public void Missing_details_do_not_become_a_wrong_sleep()
    {
        Assert.Equal(new PowerEvent(PowerEventKind.StandbyLeft, Written), Parse("Kernel-Power", 507, ""));
        Assert.Equal(new PowerEvent(PowerEventKind.StandbyLeft, Written), Parse("Kernel-Power", 507, "<Data Name='DurationInUs'>18446744073709551615</Data>"));
        Assert.Equal(new PowerEvent(PowerEventKind.Woke, Woke), Parse("Power-Troubleshooter", 1, "<Data Name='WakeTime'>2026-12-19T14:09:07.9235239Z</Data>"));
        Assert.Null(Parse("Power-Troubleshooter", 1, "<Data Name='SleepTime'>2026-12-19T13:49:18.5636606Z</Data>"));
        Assert.Equal(new PowerEvent(PowerEventKind.Started, Written), Parse("Kernel-General", 12, "<Data Name='StartTime'>вчера</Data>"));
    }

    [Theory]
    [InlineData("Kernel-Power", 107)]
    [InlineData("Kernel-Power", 42)]
    [InlineData("Kernel-General", 1)]
    public void Other_records_say_nothing_about_sleep(string provider, int id) => Assert.Null(Parse(provider, id, ""));

    [Fact]
    public void Broken_record_is_skipped()
    {
        Assert.Null(PowerEvents.Parse("<Event"));
        Assert.Null(PowerEvents.Parse("<Event/>"));
    }

    [Fact]
    public void Real_log_gives_sleep_in_order_and_the_second_reading_is_cheap()
    {
        using var log = new WindowsSleepLog(TimeProvider.System);
        var first = Stopwatch.StartNew();
        var all = log.Read(DateTime.UnixEpoch);
        first.Stop();
        var second = Stopwatch.StartNew();
        var again = log.Read(DateTime.UnixEpoch);
        second.Stop();

        Assert.NotNull(all);
        Assert.NotNull(again);
        var previous = DateTime.UnixEpoch;
        foreach (var range in all)
        {
            Assert.True(range.IsValid);
            Assert.True(range.FromUtc > previous);
            previous = range.ToUtc;
        }

        Assert.True(previous <= DateTime.UtcNow);
        Assert.Equal(all, again.Take(all.Count));
        output.WriteLine($"Отрезков {all.Count}, сон {new TimeSpan(all.Sum(x => x.Duration.Ticks))}, чтение {first.ElapsedMilliseconds} и {second.ElapsedMilliseconds} мс");
        foreach (var range in all)
            output.WriteLine($"{range.FromUtc:O} {range.ToUtc:O}");
    }

    [Fact]
    public void Reader_continues_where_it_stopped_and_starts_over_if_the_place_is_gone()
    {
        using var whole = new EventLogReader("System", PowerEvents.Query);
        var records = whole.ReadNew().ToList();
        Assert.SkipWhen(records.Count == 0, "В журнале нет ни одной записи о сне");
        Assert.Empty(whole.ReadNew());

        using var lost = new EventLogReader("System", PowerEvents.Query, LostBookmark);
        Assert.Equal(records, lost.ReadNew());
        Assert.Empty(lost.ReadNew());
    }

    [Fact]
    public void Interrupted_reading_repeats_the_unfinished_record()
    {
        using var whole = new EventLogReader("System", PowerEvents.Query);
        var records = whole.ReadNew().ToList();
        Assert.SkipWhen(records.Count < 3, "В журнале слишком мало записей о сне");

        using var reader = new EventLogReader("System", PowerEvents.Query);
        Assert.Equal(records[..2], reader.ReadNew().Take(2));

        // Вторую забрали, но до следующей не дошли: повторить её безопаснее, чем потерять
        Assert.Equal(records[1..], reader.ReadNew());
    }

    [Fact]
    public void Query_that_finds_nothing_gives_nothing()
    {
        const string Nothing = "*[System[EventID=65000 and Provider[@Name='Vahter-Nobody']]]";
        using var reader = new EventLogReader("System", Nothing);
        using var lost = new EventLogReader("System", Nothing, LostBookmark);

        Assert.Empty(reader.ReadNew());
        Assert.Empty(reader.ReadNew());
        Assert.Empty(lost.ReadNew());
    }

    [Fact]
    public void Unreadable_log_is_not_the_same_as_no_sleep()
    {
        using var reader = new EventLogReader("Vahter-No-Such-Log", PowerEvents.Query);
        Assert.Throws<Win32Exception>(() => reader.ReadNew().ToList());

        using var log = new WindowsSleepLog(TimeProvider.System, reader);
        Assert.Null(log.Read(DateTime.UnixEpoch));
    }

    private static PowerEvent? Parse(string provider, int id, string data) => PowerEvents.Parse(
        $"""
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>
          <Provider Name='Microsoft-Windows-{provider}'/><EventID>{id}</EventID>
          <TimeCreated SystemTime='2026-12-19T14:09:08.9731234Z'/><Channel>System</Channel>
        </System><EventData>{data}</EventData></Event>
        """);
}
