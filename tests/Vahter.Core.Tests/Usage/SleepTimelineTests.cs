using Vahter.Core.History;
using Vahter.Core.Usage;
using static Vahter.Core.Usage.PowerEventKind;

namespace Vahter.Core.Tests.Usage;

public sealed class SleepTimelineTests
{
    private readonly SleepTimeline _timeline = new();

    [Fact]
    public void Standby_lasts_from_entry_to_exit()
    {
        Add(StandbyEntered, 10);
        Add(StandbyLeft, 20, since: 10);
        Add(StandbyEntered, 30);
        Add(StandbyLeft, 31, since: 30);

        AssertSlept((10, 20), (30, 31));
    }

    [Fact]
    public void Exit_alone_remembers_when_the_sleep_began()
    {
        // Начало журнала уже стёрто
        Add(StandbyLeft, 20, since: 12);
        Add(StandbyLeft, 40);

        AssertSlept((12, 20));
    }

    [Fact]
    public void Hibernation_joins_the_standby_around_it()
    {
        // Так это лежит в настоящем журнале: пара у самого пробуждения записана раньше, чем сама гибернация
        Add(StandbyEntered, 10);
        Add(StandbyLeft, 20, since: 10);
        Add(StandbyEntered, 95);
        Add(StandbyLeft, 97, since: 95);
        Add(Woke, 96, since: 20);

        AssertSlept((10, 97));
    }

    [Fact]
    public void Switched_off_laptop_is_away_until_it_boots()
    {
        Add(ShutDown, 50);
        Add(Started, 80);

        AssertSlept((50, 80));
    }

    [Fact]
    public void Boot_ends_the_sleep_in_which_the_battery_died()
    {
        Add(StandbyEntered, 10);
        Add(Started, 60);
        Add(StandbyEntered, 200);
        Add(StandbyLeft, 210, since: 200);

        AssertSlept((10, 60), (200, 210));
    }

    [Fact]
    public void Shutdown_during_sleep_does_not_wake_it()
    {
        Add(StandbyEntered, 10);
        Add(ShutDown, 30);
        Add(Started, 60);

        AssertSlept((10, 60));
    }

    [Fact]
    public void Boot_after_a_crash_does_not_say_when_the_laptop_went_down()
    {
        Add(Started, 60);

        AssertSlept();
    }

    [Fact]
    public void Entry_without_an_exit_is_forgotten_at_the_next_entry()
    {
        Add(StandbyEntered, 10);
        Add(StandbyEntered, 500);
        Add(StandbyLeft, 510);

        AssertSlept((500, 510));
    }

    [Fact]
    public void Sleep_in_progress_lasts_until_now()
    {
        Add(StandbyEntered, 10);

        Assert.Equal([Range(10, 25)], _timeline.After(At(0), At(25)));
        Assert.Equal([Range(10, 40)], _timeline.After(At(0), At(40)));

        // Часы перевели назад, раньше начала сна
        Assert.Empty(_timeline.After(At(0), At(5)));

        Add(StandbyLeft, 41, since: 10);
        AssertSlept((10, 41));
    }

    [Fact]
    public void Only_sleep_that_ended_later_is_returned()
    {
        Add(StandbyLeft, 20, since: 10);
        Add(StandbyLeft, 40, since: 30);

        Assert.Equal([Range(10, 20), Range(30, 40)], _timeline.After(At(19), At(1000)));
        Assert.Equal([Range(30, 40)], _timeline.After(At(20), At(1000)));
        Assert.Empty(_timeline.After(At(40), At(1000)));
    }

    [Fact]
    public void Reading_the_log_again_changes_nothing()
    {
        for (var i = 0; i < 2; i++)
        {
            Add(StandbyEntered, 10);
            Add(StandbyLeft, 20, since: 10);
            Add(Woke, 90, since: 20);
            Add(ShutDown, 100);
            Add(Started, 120);
            AssertSlept((10, 90), (100, 120));
        }
    }

    private static DateTime At(int minute) => new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minute);

    private static TimeRange Range(int from, int to) => new(At(from), At(to));

    private void Add(PowerEventKind kind, int at, int? since = null) =>
        _timeline.Add(new PowerEvent(kind, At(at), since is { } minute ? At(minute) : null));

    private void AssertSlept(params (int From, int To)[] expected) =>
        Assert.Equal(expected.Select(x => Range(x.From, x.To)), _timeline.After(At(0), At(1000)));
}
