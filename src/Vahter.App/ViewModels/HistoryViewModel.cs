using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Charts;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;

namespace Vahter.App.ViewModels;

/// <summary>Кто и когда грузил ноутбук.</summary>
public sealed partial class HistoryViewModel : ServicePageViewModel
{
    /// <summary>Стрелку в списке держат нажатой: спрашивать про каждую строку по пути не надо.</summary>
    internal static readonly TimeSpan PickDelay = TimeSpan.FromMilliseconds(150);

    private static readonly TimeSpan[] Periods = [TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(7)];

    private readonly MergedRows<ProcessKey, HistoryData, HistoryRow> _rows;

    // Всё ниже только для потока интерфейса
    private CancellationTokenSource _picking = new();
    private Answer? _shown;
    private ProcessKey? _picked;
    private bool _isApplying;

    // null: показываем время до «сейчас», и оно идёт дальше само
    private DateTime? _end;

    public HistoryViewModel(IServiceClient client, IIconLoader icons, IUiThread ui, TimeProvider time)
        : base(client, ui, time)
    {
        _rows = new(data => data.Consumer.Key, key => new HistoryRow(key, icons));
    }

    public ObservableCollection<HistoryRow> Rows => _rows.Rows;

    /// <summary>Номер в <see cref="LoadKind"/>.</summary>
    [ObservableProperty]
    public partial int KindIndex { get; set; }

    [ObservableProperty]
    public partial HistoryRow? Selected { get; set; }

    [ObservableProperty]
    public partial string ShortageText { get; private set; } = "";

    [ObservableProperty]
    public partial ChartData? Chart { get; private set; }

    [ObservableProperty]
    public partial string ChartTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string LegendMain { get; private set; } = "";

    [ObservableProperty]
    public partial string LegendSecond { get; private set; } = "";

    /// <summary>На какое время графика смотрят.</summary>
    [ObservableProperty]
    public partial DateTime? Moment { get; set; }

    [ObservableProperty]
    public partial string Readout { get; private set; } = "";

    /// <summary>Следующий период помельче, вокруг этого времени.</summary>
    public void ZoomTo(DateTime utc)
    {
        if (PeriodIndex == 0)
            return;

        _end = PinnedOrLive(utc + (Periods[PeriodIndex - 1] / 2));
        PeriodIndex--;
    }

    protected override void OnHidden() => _picking.Cancel();

    protected override bool CanGoEarlier() => (_end ?? Now) - (2 * Periods[PeriodIndex]) > Now - IpcProtocol.MaxHistoryRange;

    protected override bool CanGoLater() => _end is not null;

    protected override void Move(int direction) => _end = PinnedOrLive((_end ?? Now) + (direction * Periods[PeriodIndex]));

    private DateTime? PinnedOrLive(DateTime end) => end >= Now ? null : end;

    partial void OnKindIndexChanged(int oldValue, int newValue)
    {
        if (newValue < 0)
            KindIndex = oldValue;
        else if (oldValue >= 0)
            Refresh();
    }

    protected override void ShowFound()
    {
        if (_shown is { } shown)
            ShowRows(shown);
    }

    partial void OnSelectedChanged(HistoryRow? value)
    {
        // Список сам сбрасывает выделение, когда строка уходит. Помним ключ: строка может вернуться
        if (_isApplying)
            return;
        _picked = value?.Key;
        if (value is not null && _shown is { } shown)
            LoadChart(shown, value);
    }

    partial void OnMomentChanged(DateTime? value) => UpdateReadout();

    protected override Func<CancellationToken, Task<Action>> Ask()
    {
        var end = _end ?? Now;
        var question = new Question(new TimeRange(end - Periods[PeriodIndex], end), (LoadKind)KindIndex, Search, _picked);
        return async cancelled =>
        {
            var answer = await AskAsync(question, cancelled).ConfigureAwait(false);
            return () => Show(answer);
        };
    }

    /// <summary>Человек выбрал другой процесс: остальное на странице уже верно.</summary>
    private void LoadChart(Answer shown, HistoryRow row)
    {
        Restart(ref _picking);
        var cancelled = _picking.Token;

        // Отсчёт идёт от выбора строки, а не с того мига, когда освободится фоновый поток
        var delay = Task.Delay(PickDelay, Time, cancelled);
        _ = Task.Run(async () =>
        {
            await delay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (cancelled.IsCancellationRequested)
                return;

            var (chart, problem) = await AskChartAsync(shown, row.Key).ConfigureAwait(false);
            Post(() =>
            {
                if (problem is not null)
                {
                    ShowProblem(problem);
                    return;
                }

                _shown = shown with { Chart = chart, ChartKey = row.Key };
                ShowChart(chart, row);
            }, cancelled);
        });
    }

    /// <summary>Не в потоке интерфейса.</summary>
    private async Task<Answer> AskAsync(Question question, CancellationToken cancelled)
    {
        var answer = new Answer { Range = question.Range, Kind = question.Kind };
        var (status, refusal) = await AskStatusAsync(cancelled).ConfigureAwait(false);
        if (status is null)
            return answer with { Problem = refusal };

        answer = answer with { Status = status };
        var response = await SendAsync(new GetTopConsumersRequest(1, question.Range, question.Kind, IpcProtocol.MaxRows), cancelled)
            .ConfigureAwait(false);
        if (response is not TopConsumersResponse { Top: var top })
            return answer with { Problem = Explain(response) };

        response = await SendAsync(new GetMemoryEventsRequest(1, question.Range, IpcProtocol.MaxRows), cancelled).ConfigureAwait(false);
        if (response is not MemoryEventsResponse { Events: var shortages })
            return answer with { Problem = Explain(response) };

        answer = answer with { Top = top, Shortages = shortages };
        if (Choose(Find(top.Rows, question.Search), question.Picked) is not { } chosen)
            return answer with { Chart = BuildChart(answer, new ProcessHistory(LoadBatch.Step, [], top.Gaps)) };

        var (chart, problem) = await AskChartAsync(answer, chosen.Key).ConfigureAwait(false);
        return answer with { Chart = chart, ChartKey = chosen.Key, Problem = problem };
    }

    private async Task<(ChartData? Chart, string? Problem)> AskChartAsync(Answer answer, ProcessKey key)
    {
        var response = await SendAsync(new GetProcessHistoryRequest(1, key, answer.Range), CancellationToken.None).ConfigureAwait(false);
        return response is ProcessHistoryResponse { History: var history }
            ? (BuildChart(answer, history), null)
            : (null, Explain(response));
    }

    private ChartData BuildChart(Answer answer, ProcessHistory history) =>
        ChartData.Build(history, answer.Kind, answer.Range, answer.Shortages, Time.LocalTimeZone);

    private void Show(Answer answer)
    {
        if (answer.Problem is { } problem)
        {
            ShowProblem(problem);
            return;
        }

        _shown = answer;
        ShowReady(answer.Status!, answer.Range.ToUtc);
        RangeText = Format.Period(ToLocal(answer.Range.FromUtc), ToLocal(answer.Range.ToUtc), ToLocal(Now));
        ShortageText = Describe(answer.Shortages);
        ShowRows(answer);
    }

    private void ShowRows(Answer answer)
    {
        var found = Find(answer.Top.Rows, Search);
        ChangeRows(() =>
        {
            _isApplying = true;
            _rows.Apply([.. found.Select(row => new HistoryData(row, MomentText(row.Key.StartedAtUtc)))]);
            Selected = Choose(found, _picked) is { } chosen ? _rows.Find(chosen.Key) : null;
            _isApplying = false;
        });

        EmptyText = found.Count > 0 ? "" : answer.Top.Rows.Count > 0 ? Format.Text(Strings.SearchEmpty, Search) : Strings.ChartEmpty;
        if (Selected?.Key == answer.ChartKey)
            ShowChart(answer.Chart, Selected);
        else if (Selected is { } row)
            LoadChart(answer, row);
        else
            ShowChart(BuildChart(answer, new ProcessHistory(LoadBatch.Step, [], answer.Top.Gaps)), null);
    }

    private void ShowChart(ChartData? chart, HistoryRow? row)
    {
        // Ответ про прежнюю строку больше не нужен, даже если он уже в пути
        Restart(ref _picking);
        Chart = chart;
        ChartTitle = row?.SpokenName ?? "";
        (LegendMain, LegendSecond) = chart?.Kind switch
        {
            LoadKind.Cpu => (Strings.LegendCpuMain, Strings.LegendCpuSecond),
            LoadKind.Memory => (Strings.LegendMemoryMain, Strings.LegendMemorySecond),
            _ => (Strings.LegendIoMain, Strings.LegendIoSecond),
        };
        UpdateReadout();
    }

    private void UpdateReadout() => Readout = Chart is not { } chart ? "" : Moment is { } time ? Describe(chart, time) : Describe(chart);

    /// <summary>Курсора нет: самое важное, то есть когда было больше всего.</summary>
    private string Describe(ChartData chart) => chart.Highest() switch
    {
        { } step => Format.Text(Strings.ReadoutHighest, Describe(chart.Kind, step.FromUtc, step)),
        null when Selected is null => "",
        null => Strings.ReadoutNothing,
    };

    private string Describe(ChartData chart, DateTime time)
    {
        var text = (chart.StepAt(time), chart.GapAt(time)?.Reason) switch
        {
            ({ } step, _) => Describe(chart.Kind, time, step),
            (_, GapReason.Away) => Format.Text(Strings.ReadoutAway, MomentText(time)),
            (_, GapReason.NotRunning) => Format.Text(Strings.ReadoutNotRunning, MomentText(time)),
            (_, GapReason.EventsLost) => Format.Text(Strings.ReadoutEventsLost, MomentText(time)),
            (_, GapReason.WriteFailed) => Format.Text(Strings.ReadoutWriteFailed, MomentText(time)),
            _ => Format.Text(Strings.ReadoutIdle, MomentText(time)),
        };

        // Попасть курсором ровно в отметку трудно
        var near = chart.Range.Duration / 200;
        return chart.Shortages.Any(shortage => (shortage.AtUtc - time).Duration() <= near) ? Format.Text(Strings.ReadoutShortage, text) : text;
    }

    private string Describe(LoadKind kind, DateTime time, ChartStep step) => kind switch
    {
        LoadKind.Cpu => Format.Text(Strings.ReadoutCpu, MomentText(time), Format.Percent(step.Main), Format.Percent(step.Second)),
        LoadKind.Memory => Format.Text(Strings.ReadoutMemory, MomentText(time), Format.Bytes((long)step.Main), Format.Bytes((long)step.Second)),
        _ => Format.Text(Strings.ReadoutIo, MomentText(time), Format.BytesPerSecond(step.Main), Format.BytesPerSecond(step.Second)),
    };

    /// <param name="shortages">Свежие первыми.</param>
    private string Describe(IReadOnlyList<MemoryEvent> shortages)
    {
        if (shortages.Count == 0)
            return "";

        var last = shortages[0];
        var text = Format.Text(
            Strings.ShortageLast, MomentText(last.AtUtc), Format.Bytes(last.AvailablePhysical), Format.Bytes(last.CommitLimit - last.CommitTotal));
        if (last.Culprits.Count > 0)
            text = Format.Text(Strings.ShortageCulprit, text, last.Culprits[0].ImageName, Format.Bytes(last.Culprits[0].Bytes));
        return shortages.Count == 1
            ? Format.Text(Strings.ShortageSingle, text)
            : Format.Count(shortages.Count, Strings.ShortagesOne, Strings.ShortagesFew, Strings.ShortagesMany, text);
    }

    private static IReadOnlyList<ConsumerRow> Find(IReadOnlyList<ConsumerRow> rows, string search) => search.Length == 0 ? rows :
    [
        .. rows.Where(row => row.ImageName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || row.ImagePath?.Contains(search, StringComparison.OrdinalIgnoreCase) == true
            || row.Key.Pid.ToString(CultureInfo.InvariantCulture).StartsWith(search, StringComparison.Ordinal)),
    ];

    /// <summary>Кого выбрал человек, а если его здесь нет или он не выбирал, то первого.</summary>
    private static ConsumerRow? Choose(IReadOnlyList<ConsumerRow> rows, ProcessKey? picked) =>
        rows.FirstOrDefault(row => row.Key == picked) ?? (rows.Count > 0 ? rows[0] : null);

    private sealed record Question(TimeRange Range, LoadKind Kind, string Search, ProcessKey? Picked);

    private sealed record Answer
    {
        public required TimeRange Range { get; init; }

        public required LoadKind Kind { get; init; }

        /// <summary>Почему показать нечего. Остального тогда может не быть.</summary>
        public string? Problem { get; init; }

        public ServiceStatus? Status { get; init; }

        public TopConsumers Top { get; init; } = new([], []);

        public IReadOnlyList<MemoryEvent> Shortages { get; init; } = [];

        public ChartData? Chart { get; init; }

        /// <summary>Чей это график. null: выбирать не из кого, на нём только пробелы.</summary>
        public ProcessKey? ChartKey { get; init; }
    }
}
