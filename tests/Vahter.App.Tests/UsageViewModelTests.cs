using Vahter.App.Resources;
using Vahter.App.ViewModels;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Usage;
using Vahter.Tests.Shared;

namespace Vahter.App.Tests;

public sealed class UsageViewModelTests : IDisposable
{
    // 25 декабря 2026, пятница, 10:00 UTC. Час и минуты в Москве: 13:00, то есть день идёт уже восемь часов
    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");
    private static readonly DateOnly Friday = new(2026, 12, 25);

    private readonly ZonedTime _time = new(new SteppedTime());
    private readonly DemoService _service;
    private readonly QueuedUi _ui = new();
    private readonly UsageViewModel _model;

    public UsageViewModelTests()
    {
        _service = new DemoService { Time = _time };
        _model = new UsageViewModel(_service, new NoIcons(), _ui, _time);
    }

    public void Dispose() => _model.Dispose();

    [Fact]
    public void Day_starts_at_five_and_says_so()
    {
        Open();

        Assert.Equal(UsageCalendar.Day(Friday, Moscow), LastRange());
        Assert.Equal("сегодня, 25 декабря, с 5:00", _model.RangeText);
        Assert.False(_model.LaterCommand.CanExecute(null));
    }

    [Fact]
    public void After_midnight_it_is_still_the_same_day()
    {
        _time.Shift = TimeSpan.FromHours(13);
        Open();

        // 2 часа ночи субботы
        Assert.Equal("сегодня, 25 декабря, с 5:00", _model.RangeText);
        _time.Shift = TimeSpan.FromHours(16.5);
        Refresh(() => _model.RangeText == "сегодня, 26 декабря, с 5:00");
    }

    [Fact]
    public void Arrows_walk_by_days_and_by_weeks()
    {
        Open();
        _model.EarlierCommand.Execute(null);
        _ui.RunUntil(() => _model.RangeText == "вчера, 24 декабря, с 5:00");
        _model.EarlierCommand.Execute(null);
        _ui.RunUntil(() => _model.RangeText == "среда, 23 декабря, с 5:00");

        _model.PeriodIndex = 1;
        _ui.RunUntil(() => _model.RangeText == "21 декабря – 27 декабря, с 5:00 понедельника");
        Assert.Equal(UsageCalendar.Week(Friday, Moscow), LastRange());
        Assert.False(_model.LaterCommand.CanExecute(null));

        _model.EarlierCommand.Execute(null);
        _ui.RunUntil(() => _model.RangeText == "14 декабря – 20 декабря, с 5:00 понедельника");
        _model.LaterCommand.Execute(null);
        _ui.RunUntil(() => LastRange() == UsageCalendar.Week(Friday, Moscow) && _ui.IsIdle);
        Assert.False(_model.LaterCommand.CanExecute(null));

        // Вернулись к текущей неделе, значит и день теперь сегодняшний
        _model.PeriodIndex = 0;
        _ui.RunUntil(() => _model.RangeText == "сегодня, 25 декабря, с 5:00");
    }

    [Fact]
    public void Older_than_kept_is_not_offered()
    {
        _model.PeriodIndex = 1;
        Open();
        var weeks = 0;
        while (_model.EarlierCommand.CanExecute(null))
        {
            _model.EarlierCommand.Execute(null);
            weeks++;
        }

        Assert.Equal(UsageCalendar.KeptDays / 7, weeks);
    }

    [Fact]
    public void Both_numbers_are_shown()
    {
        _service.FocusShare = 1;
        Open();
        var worked = Worked();
        var chrome = _model.Rows[0];

        Assert.Equal("chrome.exe", chrome.NameText);
        Assert.Equal(Format.Minutes(worked * 0.95), chrome.RunningText);
        Assert.Equal(Format.Minutes(worked * 0.38), chrome.ActiveText);
        Assert.True(chrome.ActiveWidth > 0 && chrome.ActiveWidth < chrome.RunningWidth);
        Assert.Equal("меньше минуты", _model.Rows.Single(row => row.NameText == "explorer.exe").ActiveText);
    }

    [Fact]
    public void Background_programs_are_hidden_until_asked()
    {
        Open();
        Assert.DoesNotContain(_model.Rows, row => row.NameText == "MsMpEng.exe");
        Assert.Contains("(2)", _model.BackgroundText, StringComparison.Ordinal);

        _model.ShowBackground = true;
        Assert.Equal("0 мин", _model.Rows.Single(row => row.NameText == "MsMpEng.exe").ActiveText);

        // Нашли по имени: прятать его было бы странно
        _model.ShowBackground = false;
        _model.Search = "msmp";
        Assert.Equal("MsMpEng.exe", Assert.Single(_model.Rows).NameText);
        _model.Search = "такого нет";
        Assert.Contains("такого нет", _model.EmptyText, StringComparison.Ordinal);
    }

    [Fact]
    public void Python_is_marked_as_many_programs()
    {
        Open();

        Assert.Equal(Strings.UsageManyInside, _model.Rows.Single(row => row.NameText == "python.exe").NoteText);
        Assert.Equal("", _model.Rows.Single(row => row.NameText == "chrome.exe").NoteText);
    }

    [Fact]
    public void Unknown_window_time_is_not_a_zero()
    {
        _service.FocusShare = 0;
        Open();

        Assert.All(_model.Rows, row => Assert.Equal("нет данных", row.ActiveText));
        Assert.Equal(Strings.ColumnActive, _model.ActiveHeader);
        Assert.Contains("Vahter был закрыт", _model.GapText, StringComparison.Ordinal);
    }

    [Fact]
    public void Partly_known_time_is_at_least_that_much()
    {
        Open();
        Assert.Equal(Strings.ColumnActiveAtLeast, _model.ActiveHeader);
        Assert.Contains("Vahter был закрыт", _model.GapText, StringComparison.Ordinal);

        // Служба в этот день стояла 25 минут. О них сказано один раз, а не ещё и про окна
        Assert.Equal(Strings.ColumnRunningAtLeast, _model.RunningHeader);
        Assert.StartsWith("Нет данных за 25 мин: служба Vahter не работала", _model.GapText, StringComparison.Ordinal);
        Assert.Contains($"неизвестно за {Format.Minutes(Worked() * 0.1)}", _model.GapText, StringComparison.Ordinal);
    }

    [Fact]
    public void Sleep_is_told_apart_from_work()
    {
        Open();
        Assert.Contains("спал или был выключен 3 ч 00 мин", _model.SummaryText, StringComparison.Ordinal);
        Assert.DoesNotContain("3 ч", _model.GapText, StringComparison.Ordinal);

        // Служба стояла 25 минут: работал ли тогда ноутбук, она не знает и так не говорит
        Assert.StartsWith($"Данные есть за {Format.Minutes(Worked())}", _model.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_gaps_the_laptop_work_time_is_known()
    {
        _time.Shift = -TimeSpan.FromHours(1);
        Open();

        Assert.StartsWith("Ноутбук работал 4 ч 00 мин, спал или был выключен 3 ч 00 мин", _model.SummaryText, StringComparison.Ordinal);
        Assert.Equal(Strings.ColumnRunning, _model.RunningHeader);
    }

    [Fact]
    public void Program_older_than_the_service_does_not_look_like_a_new_one()
    {
        // Первые минуты службы: сама она видела пять минут, а claude.exe запущен с утра
        UsageRow Row(string name, double minutes) => new(new UsageProgram(name, name, $@"C:\{name}"), TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(1), true);
        var known = TimeSpan.FromMinutes(5);
        _service.Report = new UsageReport([Row("old.exe", 400), Row("new.exe", 5)], 0, known, known, TimeSpan.FromHours(1));
        Open();

        Assert.StartsWith("Данные есть за 5 мин", _model.SummaryText, StringComparison.Ordinal);
        Assert.Equal(Lists.UsageListRow.BarWidth, _model.Rows[0].RunningWidth);
        Assert.InRange(_model.Rows[1].RunningWidth, 1, 3);
    }

    [Fact]
    public void Closed_page_does_not_ask()
    {
        _model.PeriodIndex = 1;
        Assert.Empty(_service.Requests);

        Open();
        _model.SetShown(false);
        _service.Requests.Clear();
        _model.PeriodIndex = 0;
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public void Silent_service_is_explained()
    {
        _service.Error = ServiceError.Unavailable;
        _model.SetShown(true);
        _ui.RunUntil(() => _model.Problem == Strings.ServiceUnavailable);
        Assert.False(_model.IsReady);

        _service.Error = null;
        Refresh(() => _model.IsReady);
        _service.Error = ServiceError.HistoryUnavailable;
        Refresh(() => _model.IsStale);
        Assert.NotEmpty(_model.Rows);
    }

    private void Open()
    {
        _model.SetShown(true);
        _ui.RunUntil(() => _model.IsReady);
    }

    private void Refresh(Func<bool> until)
    {
        _time.Stepped.Advance(UsageViewModel.RefreshInterval);
        _ui.RunUntil(until);
    }

    private TimeRange LastRange() => _service.Requests.OfType<GetUsageRequest>().Last().Range;

    /// <summary>С 5:00 до 13:00 по Москве: 3 часа сна (до 5:00 UTC) и 25 минут без службы.</summary>
    private static TimeSpan Worked() => TimeSpan.FromHours(8 - 3) - TimeSpan.FromMinutes(25);

    /// <summary>Те же ручные часы, но в известном поясе: пояс этого компьютера тест знать не должен.</summary>
    private sealed class ZonedTime(SteppedTime stepped) : TimeProvider
    {
        public SteppedTime Stepped => stepped;

        /// <summary>Насколько сейчас позже, чем показывают ручные часы.</summary>
        public TimeSpan Shift { get; set; }

        public override TimeZoneInfo LocalTimeZone => Moscow;

        public override long TimestampFrequency => stepped.TimestampFrequency;

        public override long GetTimestamp() => stepped.GetTimestamp();

        public override DateTimeOffset GetUtcNow() => stepped.GetUtcNow() + Shift;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            stepped.CreateTimer(callback, state, dueTime, period);
    }
}
