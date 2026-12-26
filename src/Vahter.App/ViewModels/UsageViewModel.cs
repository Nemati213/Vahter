using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Usage;

namespace Vahter.App.ViewModels;

/// <summary>Сколько работали программы за день или неделю.</summary>
public sealed partial class UsageViewModel : ServicePageViewModel
{
    // Приложение и служба запускаются не в одну секунду. О такой мелочи человеку говорить незачем
    private static readonly TimeSpan MinGap = TimeSpan.FromMinutes(1);

    private readonly MergedRows<string, UsageData, UsageListRow> _rows;
    private Answer? _shown;

    // null: сегодня или эта неделя, и в пять утра день сменится сам
    private DateOnly? _day;

    public UsageViewModel(IServiceClient client, IIconLoader icons, IUiThread ui, TimeProvider time)
        : base(client, ui, time) =>
        _rows = new(data => data.Usage.Program.Key, key => new UsageListRow(key, icons));

    public ObservableCollection<UsageListRow> Rows => _rows.Rows;

    /// <summary>Показать и те программы, чьё окно ни разу не было активным: в основном это службы Windows.</summary>
    [ObservableProperty]
    public partial bool ShowBackground { get; set; }

    [ObservableProperty]
    public partial string BackgroundText { get; private set; } = "";

    /// <summary>Сколько работал и спал сам ноутбук.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; private set; } = "";

    /// <summary>За какое время данных нет.</summary>
    [ObservableProperty]
    public partial string GapText { get; private set; } = "";

    [ObservableProperty]
    public partial string RunningHeader { get; private set; } = Strings.ColumnRunning;

    [ObservableProperty]
    public partial string ActiveHeader { get; private set; } = Strings.ColumnActive;

    private bool IsWeek => PeriodIndex == 1;

    private int StepDays => IsWeek ? 7 : 1;

    private DateOnly Today => UsageCalendar.DayOf(Now, Time.LocalTimeZone);

    private DateOnly Day => _day ?? Today;

    protected override bool CanGoEarlier() => Day.AddDays(-StepDays) > Today.AddDays(-UsageCalendar.KeptDays);

    protected override bool CanGoLater() => !IsCurrent(Day);

    protected override void Move(int direction)
    {
        var day = Day.AddDays(direction * StepDays);
        _day = day >= Today || IsCurrent(day) ? null : day;
    }

    protected override Func<CancellationToken, Task<Action>> Ask()
    {
        var (day, today, isWeek) = (Day, Today, IsWeek);
        var range = isWeek ? UsageCalendar.Week(day, Time.LocalTimeZone) : UsageCalendar.Day(day, Time.LocalTimeZone);
        return async cancelled =>
        {
            var (status, problem) = await AskStatusAsync(cancelled).ConfigureAwait(false);
            if (status is null)
                return () => ShowProblem(problem!);

            var response = await SendAsync(new GetUsageRequest(1, range), cancelled).ConfigureAwait(false);
            if (response is not UsageResponse { Report: var report })
                return () => ShowProblem(Explain(response));

            var now = Now;
            var elapsed = (range.ToUtc < now ? range.ToUtc : now) - range.FromUtc;
            var title = isWeek ? DescribeWeek(day) : DescribeDay(day, today);
            return () => Show(new Answer(report, elapsed), status, title, now);
        };
    }

    protected override void ShowFound()
    {
        if (_shown is not { Report: var report })
            return;

        // Окно в поиске не спрятать: человек назвал программу сам
        var windowed = report.Rows.Count(row => row.SeenActive);

        // Программа, запущенная раньше службы, считается с настоящего начала, поэтому бывает дольше самих наблюдений
        var longest = report.Rows.Select(row => row.Running).Append(report.RunKnown).Max();
        var found = report.Rows
            .Where(row => ShowBackground || row.SeenActive || Search.Length > 0)
            .Where(row => row.Program.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || row.Program.Path.Contains(Search, StringComparison.OrdinalIgnoreCase))
            .Select(row => new UsageData(row, report.FocusKnown > TimeSpan.Zero, longest))
            .ToList();
        ChangeRows(() => _rows.Apply(found));

        BackgroundText = Format.Text(Strings.UsageShowBackground, report.Rows.Count - windowed + report.Omitted);
        EmptyText = found.Count > 0 ? ""
            : Search.Length > 0 ? Format.Text(Strings.SearchEmpty, Search)
            : report.Rows.Count > 0 ? Strings.UsageOnlyBackground
            : Strings.ChartEmpty;
    }

    partial void OnShowBackgroundChanged(bool value) => ShowFound();

    private void Show(Answer answer, ServiceStatus status, string title, DateTime now)
    {
        _shown = answer;
        ShowReady(status, now);
        RangeText = title;

        var report = answer.Report;
        var runGap = answer.Elapsed - report.RunKnown - report.Away;

        // Всё, чего не знала служба, неизвестно и об окнах: второй раз об этом не говорим
        var focusGap = answer.Elapsed - report.FocusKnown - report.Away - (runGap > TimeSpan.Zero ? runGap : TimeSpan.Zero);

        // С пробелом неизвестно, работал ли ноутбук всё остальное время: известно только, сколько его видела служба
        var (worked, workedAndSlept) = runGap >= MinGap
            ? (Strings.UsageKnown, Strings.UsageKnownAndSlept)
            : (Strings.UsageWorked, Strings.UsageWorkedAndSlept);
        SummaryText = Format.Text(
            report.Away >= MinGap ? workedAndSlept : worked, Format.Minutes(report.RunKnown), Format.Minutes(report.Away));
        GapText = string.Join(". ", new[]
        {
            runGap >= MinGap ? Format.Text(Strings.UsageRunGap, Format.Minutes(runGap)) : "",
            focusGap >= MinGap ? Format.Text(Strings.UsageFocusGap, Format.Minutes(focusGap)) : "",
        }.Where(text => text.Length > 0));
        RunningHeader = runGap >= MinGap ? Strings.ColumnRunningAtLeast : Strings.ColumnRunning;
        ActiveHeader = report.FocusKnown > TimeSpan.Zero && (runGap >= MinGap || focusGap >= MinGap)
            ? Strings.ColumnActiveAtLeast
            : Strings.ColumnActive;
        ShowFound();
    }

    private bool IsCurrent(DateOnly day) => IsWeek ? UsageCalendar.WeekOf(day) == UsageCalendar.WeekOf(Today) : day == Today;

    private static string DescribeDay(DateOnly day, DateOnly today) => Format.Text(
        Strings.UsageDay,
        day == today ? Strings.Today : day == today.AddDays(-1) ? Strings.Yesterday : Format.DayOfWeek(day),
        Format.Date(day),
        UsageCalendar.DayStartHour);

    private static string DescribeWeek(DateOnly day)
    {
        var monday = UsageCalendar.WeekOf(day);
        return Format.Text(Strings.UsageWeek, Format.Date(monday), Format.Date(monday.AddDays(6)), UsageCalendar.DayStartHour);
    }

    /// <param name="Elapsed">Сколько уже прошло от начала дня или недели.</param>
    private sealed record Answer(UsageReport Report, TimeSpan Elapsed);
}
