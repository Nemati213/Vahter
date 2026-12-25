using Vahter.Core.History;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Usage;

public sealed class UsageCounterTests
{
    private const string Browser = @"C:\Chrome\chrome.exe";
    private const string Game = @"C:\Games\game.exe";

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // Понедельник, 13:00 в Москве
    private static readonly DateTime Noon = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Hour_of_twenty_browser_processes_is_an_hour()
    {
        var laptop = new Laptop(Noon);
        var main = laptop.Start(Browser);
        for (var i = 0; i < 19; i++)
        {
            var tab = laptop.Start(Browser);
            laptop.Work(3 * Minute);
            if (i % 2 == 0)
                laptop.Exit(tab);
        }

        laptop.Work(3 * Minute);
        laptop.Exit(main);
        laptop.SaveAll();

        Assert.Equal(Hour, laptop.Saved.Running(Browser));
        Assert.Equal(Hour, laptop.Saved.RunKnown);
        Assert.Equal(TimeSpan.Zero, laptop.Saved.Away);
    }

    [Fact]
    public void Time_between_two_runs_is_not_counted()
    {
        var laptop = new Laptop(Noon + (10 * Minute));
        laptop.Exit(StartAndWork(laptop, Game, 10 * Minute));
        laptop.Work(20 * Minute);
        laptop.Exit(StartAndWork(laptop, Game, 7 * Minute));
        laptop.SaveAll();

        Assert.Equal(17 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(
            [5 * Minute, 5 * Minute, 5 * Minute, 2 * Minute],
            laptop.Saved.Quarters.Where(x => x.Programs.Count > 0).Select(x => x.Programs[0].Running));
    }

    [Fact]
    public void Saving_every_minute_gives_the_same_as_saving_once()
    {
        var often = Day(new Laptop(Noon), saveEveryMinute: true);
        var once = Day(new Laptop(Noon), saveEveryMinute: false);

        Assert.Equivalent(once.Saved.Quarters, often.Saved.Quarters, strict: true);
        Assert.Equal(once.Progress, often.Progress);

        static Laptop Day(Laptop laptop, bool saveEveryMinute)
        {
            for (var i = 0; i < 40; i++)
            {
                var key = laptop.Start(i % 3 == 0 ? Browser : Game);
                laptop.Work(80 * Second);
                laptop.Focus(key, 30 * Second);
                if (i % 4 == 0)
                    laptop.Sleep(5 * Minute);
                if (i % 2 == 0)
                    laptop.Exit(key);
                if (saveEveryMinute)
                    laptop.Save();
            }

            laptop.SaveAll();
            return laptop;
        }
    }

    [Fact]
    public void Night_work_stays_in_one_day_and_early_morning_splits()
    {
        var moscow = TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time");
        var day = UsageCalendar.Day(new DateOnly(2026, 12, 21), moscow);
        var night = new Laptop(day.FromUtc.AddHours(18));
        StartAndWork(night, Game, 4 * Hour);
        night.SaveAll();
        var morning = new Laptop(day.ToUtc.AddHours(-1));
        StartAndWork(morning, Game, 2 * Hour);
        morning.SaveAll();

        Assert.Equal(4 * Hour, night.Saved.In(day).Running(Game));
        Assert.Equal(Hour, morning.Saved.In(day).Running(Game));
        Assert.Equal(Hour, morning.Saved.In(UsageCalendar.Day(new DateOnly(2026, 12, 22), moscow)).Running(Game));
    }

    [Fact]
    public void Sleep_is_taken_out_of_both_numbers_on_its_own_side_of_the_day()
    {
        var moscow = TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time");
        var day = UsageCalendar.Day(new DateOnly(2026, 12, 21), moscow);
        var laptop = new Laptop(day.ToUtc.AddHours(-2));
        var game = StartAndWork(laptop, Game, Hour);
        laptop.Sleep(3 * Hour);
        laptop.Work(Hour);
        laptop.Focus(game, 10 * Minute);
        laptop.SaveAll();

        var (before, after) = (laptop.Saved.In(day), laptop.Saved.In(UsageCalendar.Day(new DateOnly(2026, 12, 22), moscow)));
        Assert.Equal((Hour, Hour, Hour), (before.Running(Game), before.RunKnown, before.Away));
        Assert.Equal((Hour, Hour, 2 * Hour), (after.Running(Game), after.RunKnown, after.Away));
        Assert.Equal(10 * Minute, after.Active(Game));
    }

    [Fact]
    public void Sleep_is_taken_out_even_if_the_service_kept_working()
    {
        // Так бывает в Modern Standby: экран погас, а программы ещё идут
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 8 * Minute);
        laptop.WriteSleep(Noon + (2 * Minute), Noon + (5 * Minute));
        laptop.WriteSleep(Noon + (4 * Minute), Noon + (6 * Minute));
        laptop.Focus(game, 8 * Minute);
        laptop.SaveAll();

        Assert.Equal(4 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(4 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(4 * Minute, laptop.Saved.FocusKnown);
        Assert.Equal(4 * Minute, laptop.Saved.Away);
    }

    [Fact]
    public void Freeze_without_a_sleep_record_is_a_gap()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 5 * Minute);
        laptop.Freeze(11 * Second);
        laptop.Work(5 * Minute);
        laptop.Focus(game, Noon + Minute, laptop.Now);
        laptop.SaveAll();

        Assert.Equal(10 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(10 * Minute, laptop.Saved.RunKnown);
        Assert.Equal(9 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(9 * Minute, laptop.Saved.FocusKnown);
        Assert.Equal(TimeSpan.Zero, laptop.Saved.Away);
    }

    [Fact]
    public void Seconds_around_sleep_are_work_and_not_a_gap()
    {
        var laptop = new Laptop(Noon);
        StartAndWork(laptop, Game, 5 * Minute);
        laptop.WriteSleep(laptop.Now + (4 * Second), laptop.Now + Hour - (6 * Second));
        laptop.Freeze(Hour);
        laptop.Work(5 * Minute);
        laptop.SaveAll();

        Assert.Equal((10 * Minute) + (10 * Second), laptop.Saved.Running(Game));
        Assert.Equal((10 * Minute) + (10 * Second), laptop.Saved.RunKnown);
        Assert.Equal(Hour - (10 * Second), laptop.Saved.Away);
    }

    [Fact]
    public void Sleep_record_may_be_late()
    {
        var laptop = new Laptop(Noon);
        StartAndWork(laptop, Game, 5 * Minute);
        var asleep = laptop.Now;
        laptop.Freeze(Hour);
        laptop.Work(Minute);

        // До записи о сне решать рано, и пауза остаётся на потом
        laptop.Save();
        Assert.Equal(asleep, laptop.Progress.RunUntilUtc);
        Assert.Equal(5 * Minute, laptop.Saved.RunKnown);

        laptop.WriteSleep(asleep, asleep + Hour);
        laptop.Work(5 * Minute);
        laptop.SaveAll();

        Assert.Equal(11 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(Hour, laptop.Saved.Away);
    }

    [Fact]
    public void Last_minutes_are_shown_before_they_are_saved()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 5 * Minute);
        laptop.Focus(game, Minute);
        laptop.Save();

        Assert.Equal(3 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(2 * Minute, laptop.Peek().Running(Game));
        Assert.Equal(Minute, laptop.Peek().Active(Game));

        laptop.SaveAll();
        Assert.Equal(5 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(Minute, laptop.Saved.Active(Game));
        Assert.Empty(laptop.Peek().Quarters);
    }

    [Fact]
    public void After_a_restart_living_process_worked_all_along_but_the_time_is_unknown()
    {
        var laptop = new Laptop(Noon);
        laptop.Start(Browser);
        var game = StartAndWork(laptop, Game, 10 * Minute);
        laptop.SaveAll();
        var missed = laptop.Now + (4 * Minute);

        laptop.Restart(10 * Minute, sleepKnownSince: Noon.AddDays(-1), exitedMeanwhile: game);
        laptop.Start(@"C:\late.exe", createdUtc: missed);
        laptop.Work(10 * Minute);
        laptop.SaveAll();

        Assert.Equal(30 * Minute, laptop.Saved.Running(Browser));
        Assert.Equal(10 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(16 * Minute, laptop.Saved.Running(@"C:\late.exe"));
        Assert.Equal(20 * Minute, laptop.Saved.RunKnown);
    }

    [Fact]
    public void Time_before_the_first_sleep_record_is_not_counted()
    {
        var created = Noon.AddDays(-20);
        var known = new Laptop(Noon, sleepKnownSince: Noon.AddDays(-2));
        known.WriteSleep(Noon.AddDays(-2), Noon.AddDays(-1));
        known.Start(Game, created);
        known.SaveAll();
        var unknown = new Laptop(Noon);
        unknown.Start(Game, created);
        unknown.Work(Minute);
        unknown.SaveAll();
        var stoppedLongAgo = new Laptop(Noon, new UsageProgress(Noon.AddDays(-15), null), Noon.AddDays(-1));
        stoppedLongAgo.Start(Game, created);
        stoppedLongAgo.SaveAll();

        Assert.Equal(24 * Hour, known.Saved.Running(Game));
        Assert.Equal(24 * Hour, known.Saved.Away);
        Assert.Equal(TimeSpan.Zero, known.Saved.RunKnown);
        Assert.Equal(Minute, unknown.Saved.Running(Game));
        Assert.Equal(24 * Hour, stoppedLongAgo.Saved.Running(Game));
    }

    [Fact]
    public void Lost_events_make_the_time_unknown_but_do_not_stop_programs()
    {
        var laptop = new Laptop(Noon);
        StartAndWork(laptop, Game, 10 * Minute);
        laptop.Counter.Add(new ProcessEventsLost(laptop.Now, laptop.Now - (3 * Minute)));
        laptop.SaveAll();

        Assert.Equal(10 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(7 * Minute, laptop.Saved.RunKnown);
    }

    [Fact]
    public void Events_may_repeat_and_come_in_any_order()
    {
        var laptop = new Laptop(Noon);
        var game = laptop.Start(Game);
        var early = new ProcessKey(1000, Noon.ToFileTimeUtc());
        laptop.Work(Minute);
        laptop.Exit(game);
        laptop.Exit(early);
        laptop.Work(Minute);

        // Снимок сделан до того, как оба закрылись, а дошёл позже
        laptop.Counter.Add(laptop.Started(game, Game));
        laptop.Counter.Add(laptop.Started(early, Browser));
        laptop.Exit(early);
        laptop.Work(Minute);
        laptop.SaveAll();

        Assert.Equal(Minute, laptop.Saved.Running(Game));
        Assert.Equal(Minute, laptop.Saved.Running(Browser));
    }

    [Fact]
    public void Process_without_a_path_is_counted_once_the_path_is_known()
    {
        var laptop = new Laptop(Noon);
        var key = laptop.Start(null);
        laptop.Work(Minute);
        Assert.Equal(0, laptop.Focus(key, Minute));
        laptop.SaveAll();
        Assert.Empty(laptop.Saved.Programs);

        laptop.Counter.Add(laptop.Started(key, Game));
        laptop.Work(Minute);
        Assert.Equal(1, laptop.Focus(key, 2 * Minute));
        laptop.SaveAll();

        // Первая минута уже отдана без этой программы, поэтому и окну она не засчитана
        Assert.Equal(Minute, laptop.Saved.Running(Game));
        Assert.Equal(Minute, laptop.Saved.Active(Game));
    }

    [Fact]
    public void Updated_program_is_one_row_with_the_new_path()
    {
        var laptop = new Laptop(Noon);
        var old = laptop.Start(@"C:\Discord\app-1.0.9001\Discord.exe");
        laptop.Work(Minute);
        laptop.Start(@"C:\Discord\app-1.0.9002\Discord.exe");
        laptop.Exit(old);
        laptop.Work(Minute);
        laptop.SaveAll();

        Assert.Equal(@"C:\Discord\app-1.0.9002\Discord.exe", Assert.Single(laptop.Saved.Programs).Path);
        Assert.Equal(2 * Minute, laptop.Saved.Running(@"C:\Discord\app-1.0.9001\Discord.exe"));
    }

    [Fact]
    public void Nobody_active_is_known_and_silence_is_a_gap()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 9 * Minute);
        Assert.Equal(1, laptop.Focus(game, Noon, Noon + (2 * Minute)));
        Assert.Equal(1, laptop.Focus(null, Noon + (2 * Minute), Noon + (5 * Minute)));
        laptop.SaveAll();

        Assert.Equal(2 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(5 * Minute, laptop.Saved.FocusKnown);
        Assert.Equal(9 * Minute, laptop.Saved.RunKnown);
        Assert.Equal(Noon + (5 * Minute), laptop.Progress.FocusUntilUtc);
    }

    [Fact]
    public void Focus_may_come_after_the_running_time_is_saved()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 9 * Minute);
        laptop.Exit(game);
        laptop.SaveAll();
        Assert.Equal(1, laptop.Focus(game, 9 * Minute));
        laptop.SaveAll();

        Assert.Equal(9 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(9 * Minute, laptop.Saved.Active(Game));
    }

    [Fact]
    public void Focus_from_the_future_old_repeated_or_foreign_is_not_believed()
    {
        var laptop = new Laptop(Noon);
        var game = laptop.Start(Game);
        var foreign = laptop.Start(Browser, session: 2);
        laptop.Work(20 * Minute);

        Assert.Equal(0, laptop.Focus(game, laptop.Now, laptop.Now + Hour));
        Assert.Equal(0, laptop.Focus(game, Noon, Noon + (10 * Minute)));
        Assert.Equal(0, laptop.Focus(game, laptop.Now, laptop.Now - Minute));
        Assert.Equal(0, laptop.Focus(foreign, Minute));
        Assert.Equal(0, laptop.Focus(new ProcessKey(game.Pid, game.CreateTime + 1), Minute));

        // Лишнее по краям отрезается: остаются последние десять минут до «сейчас»
        Assert.Equal(1, laptop.Focus(game, Noon, laptop.Now + Hour));
        Assert.Equal(0, laptop.Focus(null, 5 * Minute));
        laptop.SaveAll();
        Assert.Equal(0, laptop.Focus(game, 5 * Minute));
        laptop.SaveAll();

        Assert.Equal(10 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(10 * Minute, laptop.Saved.FocusKnown);
        Assert.Equal(TimeSpan.Zero, laptop.Saved.Active(Browser));
    }

    [Fact]
    public void Focus_of_a_process_that_exited_long_ago_gives_nothing()
    {
        var laptop = new Laptop(Noon);
        laptop.Exit(StartAndWork(laptop, Browser, Minute));
        var game = StartAndWork(laptop, Game, Minute);
        laptop.Exit(game);
        laptop.Work((12 * Minute) - (5 * Second));
        laptop.Save();
        laptop.Focus(game, 10 * Second);
        laptop.Work(Minute);
        laptop.Save();
        laptop.Work(5 * Minute);
        laptop.Save();

        Assert.Equal(Minute, laptop.Saved.Running(Game));
        Assert.Equal(TimeSpan.Zero, laptop.Saved.Active(Game));
        Assert.Equal(TimeSpan.Zero, laptop.Saved.FocusKnown);
    }

    [Fact]
    public void Focus_saved_before_a_restart_is_not_counted_again()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 5 * Minute);
        laptop.Focus(game, 3 * Minute);
        laptop.SaveAll();

        laptop.Restart(Minute, sleepKnownSince: Noon);
        laptop.Work(Minute);
        laptop.Focus(game, 7 * Minute);
        laptop.SaveAll();

        Assert.Equal(5 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(7 * Minute, laptop.Saved.Running(Game));
    }

    [Fact]
    public void Clock_moved_forward_leaves_a_gap()
    {
        var laptop = new Laptop(Noon);
        StartAndWork(laptop, Game, 5 * Minute);
        laptop.SetClock(laptop.Now + (5 * Second));
        laptop.Work(5 * Minute);
        laptop.SetClock(laptop.Now + (3 * Hour));
        laptop.Work(5 * Minute);
        laptop.SaveAll();

        Assert.Equal(15 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(15 * Minute, laptop.Saved.RunKnown);
    }

    [Fact]
    public void Clock_moved_back_does_not_count_the_same_hour_twice()
    {
        var laptop = new Laptop(Noon);
        var game = StartAndWork(laptop, Game, 30 * Minute);
        laptop.Focus(game, 10 * Minute);
        laptop.SaveAll();
        laptop.SetClock(Noon + (10 * Minute));
        for (var i = 0; i < 30; i++)
        {
            laptop.Work(Minute);
            laptop.Focus(game, Minute);
            laptop.Save();
        }

        laptop.SaveAll();

        Assert.Equal(40 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(40 * Minute, laptop.Saved.RunKnown);
        Assert.Equal(20 * Minute, laptop.Saved.Active(Game));
    }

    [Fact]
    public void Wrong_clock_that_was_corrected_back_loses_nothing_after_the_correction()
    {
        // Часы ушли на три часа вперёд и вернулись: эти три часа ещё не считались
        var laptop = new Laptop(Noon);
        StartAndWork(laptop, Game, 10 * Minute);
        laptop.SetClock(laptop.Now + (3 * Hour));
        laptop.Work(10 * Minute);
        laptop.Save();
        laptop.SetClock(Noon + (20 * Minute));
        laptop.Work(Hour);
        laptop.SaveAll();

        Assert.Equal(Hour, laptop.Saved.In(new TimeRange(Noon + (15 * Minute), Noon + (2 * Hour))).Running(Game));
        Assert.Equal((10 * Minute) + (8 * Minute) + Hour, laptop.Saved.Running(Game));
    }

    [Fact]
    public void Year_2030_does_not_stop_the_count()
    {
        var future = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var laptop = new Laptop(future);
        var game = StartAndWork(laptop, Game, 10 * Minute);
        laptop.Focus(game, Minute);
        laptop.SaveAll();

        // Часы поправили при работающей службе, а потом ещё раз между её запусками
        laptop.SetClock(Noon);
        laptop.Work(5 * Minute);
        laptop.Focus(game, 5 * Minute);
        laptop.SaveAll();
        Assert.Equal(new UsageProgress(laptop.Now, laptop.Now), laptop.Progress);

        var next = new Laptop(Noon, new UsageProgress(future, future), Noon.AddDays(-1));
        var old = next.Start(Game, createdUtc: future);
        next.Work(5 * Minute);
        next.Focus(old, 5 * Minute);
        next.SaveAll();

        var day = new TimeRange(Noon, Noon + Hour);
        foreach (var saved in (Totals[])[laptop.Saved.In(day), next.Saved])
        {
            Assert.Equal(5 * Minute, saved.Running(Game));
            Assert.Equal(5 * Minute, saved.Active(Game));
            Assert.Equal(5 * Minute, saved.RunKnown);
        }

        Assert.Equal(new UsageProgress(next.Now, next.Now), next.Progress);
    }

    [Fact]
    public void Clock_behind_the_saved_progress_waits_until_it_catches_up()
    {
        var until = Noon + (10 * Minute);
        var laptop = new Laptop(Noon, new UsageProgress(until, until), Noon.AddDays(-1));
        var game = laptop.Start(Game);
        for (var i = 0; i < 15; i++)
        {
            laptop.Work(Minute);
            laptop.Focus(game, Minute);
            laptop.SaveAll();
            Assert.True(laptop.Progress.RunUntilUtc >= until);
        }

        Assert.Equal(5 * Minute, laptop.Saved.Running(Game));
        Assert.Equal(5 * Minute, laptop.Saved.Active(Game));
        Assert.Equal(5 * Minute, laptop.Saved.RunKnown);
    }

    [Fact]
    public void Nothing_is_counted_before_the_first_tick()
    {
        var progress = new UsageProgress(Noon, Noon + Second);
        var counter = new UsageCounter(progress, null);

        Assert.Empty(counter.Peek([]));
        var addition = counter.Take(Noon + Hour, []);

        Assert.Empty(addition.Quarters);
        Assert.Equal(progress, addition.Progress);
        Assert.Equal(Noon, counter.SleepSinceUtc);
    }

    /// <summary>Случайные дни: что бы ни случилось, числа не противоречат друг другу. Проверяет их Laptop при каждой записи.</summary>
    [Fact]
    public void Numbers_stay_honest_whatever_happens()
    {
        for (var seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            var laptop = new Laptop(Noon, sleepKnownSince: Noon.AddDays(-1));
            var known = new List<ProcessKey>();
            var restarts = 0;
            for (var i = 0; i < 250; i++)
            {
                switch (random.Next(12))
                {
                    case 0 or 1:
                        known.Add(laptop.Start($@"C:\{random.Next(5)}\app.exe", laptop.Now.AddSeconds(-random.Next(400)), random.Next(8) == 0 ? 2 : 1));
                        break;
                    case 2 when known.Count > 0:
                        laptop.Exit(known[random.Next(known.Count)]);
                        break;
                    case 3 or 4 or 5:
                        laptop.Focus(
                            known.Count > 0 && random.Next(4) > 0 ? known[random.Next(known.Count)] : null,
                            laptop.Now.AddSeconds(-random.Next(700)),
                            laptop.Now.AddSeconds(random.Next(60) - 50));
                        break;
                    case 6:
                        laptop.Sleep(TimeSpan.FromSeconds(random.Next(3000)));
                        break;
                    case 7:
                        // Запись о сне бывает и поздней, и поверх работы
                        var asleep = laptop.Now.AddSeconds(-random.Next(600));
                        laptop.WriteSleep(asleep, asleep.AddSeconds(random.Next(300)));
                        break;
                    case 8:
                        laptop.Freeze(TimeSpan.FromSeconds(random.Next(40)));
                        break;
                    case 9 when random.Next(4) == 0:
                        laptop.SetClock(laptop.Now.AddSeconds(random.Next(8000) - 4000));
                        break;
                    case 10 when random.Next(6) == 0:
                        laptop.Restart(TimeSpan.FromSeconds(random.Next(900)), laptop.Now.AddDays(-1));
                        restarts++;
                        break;
                    case 11:
                        laptop.Save();
                        break;
                    default:
                        laptop.Work(TimeSpan.FromSeconds(random.Next(200)));
                        break;
                }
            }

            laptop.SaveAll();
            Assert.True(laptop.Saved.RunKnown > TimeSpan.Zero && laptop.Saved.FocusKnown > TimeSpan.Zero, $"Пустой день, seed {seed}, запусков {restarts}");
        }
    }

    private static ProcessKey StartAndWork(Laptop laptop, string path, TimeSpan time)
    {
        var key = laptop.Start(path);
        laptop.Work(time);
        return key;
    }
}
