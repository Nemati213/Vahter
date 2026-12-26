using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Usage;

public sealed class FocusLogTests
{
    private static readonly DateTime Start = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
    private static readonly ProcessKey Browser = new(10, 1000);
    private static readonly ProcessKey Game = new(20, 2000);

    private readonly FocusLog _log = new();

    [Fact]
    public void Same_window_is_one_interval_however_often_it_is_seen()
    {
        See(0, Browser);
        See(5, Browser);
        See(10, Browser);
        See(12, Game);
        See(17, Game);

        AssertPending((0, 12, Browser), (12, 17, Game));
    }

    [Fact]
    public void Nobody_is_told_and_unknown_is_left_out()
    {
        See(0, Browser);
        _log.Observe(FocusSample.Nobody, At(5));
        _log.Observe(FocusSample.Unknown, At(9));
        See(10, Browser);
        See(15, Browser);

        AssertPending((0, 5, Browser), (5, 9, null), (10, 15, Browser));
    }

    [Fact]
    public void Time_between_rare_observations_is_unknown()
    {
        var gap = (int)FocusLog.MaxGap.TotalSeconds;
        See(0, Browser);
        See(gap, Browser);
        See((2 * gap) + 1, Browser);
        See((2 * gap) + 6, Browser);

        AssertPending((0, gap, Browser), ((2 * gap) + 1, (2 * gap) + 6, Browser));
    }

    [Fact]
    public void Accepted_is_forgotten_and_what_grew_meanwhile_stays()
    {
        See(0, Browser);
        See(5, Game);
        See(10, Game);
        var sent = _log.Pending();
        See(15, Game);
        _log.Forget(sent[^1].ToUtc);

        AssertPending((10, 15, Game));
        _log.Forget(At(15));
        Assert.Empty(_log.Pending());
    }

    [Fact]
    public void One_request_is_never_too_big()
    {
        for (var i = 0; i <= 40; i++)
            See(i, i % 2 == 0 ? Browser : Game);

        var first = _log.Pending();
        Assert.Equal(IpcProtocol.MaxFocusIntervals, first.Count);
        _log.Forget(first[^1].ToUtc);

        Assert.Equal(40 - IpcProtocol.MaxFocusIntervals, _log.Pending().Count);
    }

    [Fact]
    public void Old_intervals_are_not_kept()
    {
        var age = (int)IpcProtocol.MaxFocusAge.TotalSeconds;
        See(0, Browser);
        See(5, Game);
        for (var second = 10; second <= age + 5; second += 5)
            See(second, Game);

        // Служба всё равно не взяла бы отрезок, который кончился раньше чем десять минут назад
        AssertPending((5, age + 5, Game));
    }

    [Fact]
    public void Clock_moved_back_leaves_no_intervals_from_the_future()
    {
        See(100, Browser);
        See(105, Game);
        See(110, Game);
        See(107, Browser);
        See(112, Browser);

        AssertPending((100, 105, Browser), (105, 107, Game), (107, 112, Browser));

        See(50, Game);
        See(55, Game);
        AssertPending((50, 55, Game));
    }

    [Fact]
    public void Service_accepts_everything_that_is_reported()
    {
        // Те же отрезки проходят через настоящий счётчик службы
        var laptop = new Laptop(Start);
        var game = laptop.Start(@"C:\Games\game.exe");
        for (var i = 0; i < 24; i++)
        {
            _log.Observe(i % 6 == 5 ? FocusSample.Nobody : FocusSample.Of(game), laptop.Now);
            laptop.Work(TimeSpan.FromSeconds(5));
        }

        var pending = _log.Pending();
        Assert.Equal(pending.Count, laptop.Counter.AddFocus(pending, Laptop.Session, laptop.Now));
        laptop.SaveAll();

        Assert.Equal(TimeSpan.FromSeconds(100), laptop.Saved.Active(@"C:\Games\game.exe"));
        Assert.Equal(TimeSpan.FromSeconds(115), laptop.Saved.FocusKnown);
    }

    private static DateTime At(int second) => Start.AddSeconds(second);

    private void See(int second, ProcessKey key) => _log.Observe(FocusSample.Of(key), At(second));

    private void AssertPending(params (int From, int To, ProcessKey? Key)[] expected) =>
        Assert.Equal(expected.Select(x => new FocusInterval(At(x.From), At(x.To), x.Key)), _log.Pending());
}
