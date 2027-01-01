using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Startup;

namespace Vahter.App.ViewModels;

/// <summary>Что запускается вместе с Windows и сколько это занимает сейчас. Только показ: менять автозагрузку здесь нечем.</summary>
public sealed partial class StartupViewModel : ObservableObject, IRowsPage, IDisposable
{
    private readonly IStartupSource _source;
    private readonly IProcessMonitor _monitor;
    private readonly IProcessDescriber _describer;
    private readonly IUiThread _ui;
    private readonly FramePump<Picture> _pump;
    private readonly MergedRows<string, StartupData, StartupRow> _rows;

    // Пишет поток интерфейса, читает фоновая сборка
    private volatile StartupReport? _report;
    private volatile bool _isShown;

    // Только для потока интерфейса
    private Picture? _picture;
    private Dictionary<string, int>? _order;
    private int _asked;

    public StartupViewModel(IStartupSource source, IProcessMonitor monitor, IProcessDescriber describer, IIconLoader icons, IUiThread ui)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        _source = source;
        _monitor = monitor;
        _describer = describer;
        _ui = ui;
        _rows = new(data => data.Entry.Id, id => new StartupRow(id, icons));
        _pump = new FramePump<Picture>(Build, Apply, static () => { }, ui);
        _monitor.FrameReady += OnFrame;
    }

    public event Action<bool>? RowsChanging;

    public ObservableCollection<StartupRow> Rows => _rows.Rows;

    /// <summary>Сколько включено, сколько из них работает и сколько они занимают вместе.</summary>
    [ObservableProperty]
    public partial string SummaryText { get; private set; } = "";

    /// <summary>Что прочитать не вышло. Без этого список выглядел бы полным.</summary>
    [ObservableProperty]
    public partial string ProblemText { get; private set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = Strings.StartupReading;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    /// <summary>Страницу открыли или закрыли. Автозагрузка читается при каждом открытии, на закрытой ничего не делается.</summary>
    public void SetShown(bool isShown)
    {
        if (isShown == _isShown)
            return;

        _isShown = isShown;
        if (isShown)
            _ = ReadAsync();
    }

    public void Dispose() => _monitor.FrameReady -= OnFrame;

    private void OnFrame(MonitorFrame frame)
    {
        if (_isShown && _report is not null)
            _pump.Request();
    }

    private async Task ReadAsync()
    {
        var asked = ++_asked;
        var report = await Task.Run(_source.Read).ConfigureAwait(false);
        _ui.Post(() =>
        {
            // Пока читали, страницу открыли ещё раз: тот ответ свежее
            if (asked != _asked)
                return;

            _report = report;
            _order = null;
            _pump.Request();
        });
    }

    private Picture? Build()
    {
        if (_report is not { } report)
            return null;

        return new Picture(report, _monitor.LastFrame is { } frame
            ? StartupLoad.Measure(report.Entries, frame, key => _describer.Describe(key).ImagePath)
            : null);
    }

    private void Apply(Picture picture)
    {
        // Картинка по прежнему списку: новая уже готовится
        if (picture.Report != _report)
            return;

        _picture = picture;
        ShowFound();
    }

    private void ShowFound()
    {
        if (_picture is not { Report: var report, Loads: var loads })
            return;

        var order = loads is null ? Sort(report, null) : _order ??= Sort(report, loads);
        var found = report.Entries
            .Where(IsFound)
            .OrderBy(entry => order[entry.Id])
            .Select(entry => new StartupData(
                entry, loads is not null && loads.ById.TryGetValue(entry.Id, out var load) ? load : null, loads is not null))
            .ToList();
        RowsChanging?.Invoke(true);
        _rows.Apply(found);
        RowsChanging?.Invoke(false);

        var on = report.Entries.Count(entry => entry.IsOn);
        SummaryText = loads is null
            ? Format.Text(Strings.StartupSummary, on, report.Entries.Count)
            : Format.Text(Strings.StartupSummaryNow, on, report.Entries.Count,
                report.Entries.Count(entry => entry.IsOn && loads.ById.ContainsKey(entry.Id)),
                Format.Bytes(loads.On.Total.WorkingSetBytes));
        ProblemText = report.Unread.Count == 0 ? ""
            : Format.Text(Strings.StartupUnread, string.Join(", ", report.Unread.Select(StartupRow.NameOf)));
        EmptyText = found.Count > 0 ? ""
            : Search.Length > 0 ? Format.Text(Strings.SearchEmpty, Search)
            : Strings.StartupEmpty;
    }

    /// <summary>
    /// Включённые сверху, среди них первыми самые большие. Порядок держится, пока страницу не откроют заново: память меняется
    /// каждую секунду, и строки прыгали бы.
    /// </summary>
    private static Dictionary<string, int> Sort(StartupReport report, StartupLoads? loads) => report.Entries
        .OrderByDescending(entry => entry.IsOn)
        .ThenByDescending(entry => loads?.ById.GetValueOrDefault(entry.Id).Total.WorkingSetBytes ?? 0)
        .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(entry => entry.Id, StringComparer.Ordinal)
        .Select((entry, index) => (entry.Id, index))
        .ToDictionary(x => x.Id, x => x.index, StringComparer.Ordinal);

    private bool IsFound(StartupEntry entry) => new[] { entry.Name, entry.RawName, entry.Company, entry.Command, entry.Path }
        .Any(text => text?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true);

    partial void OnSearchChanged(string value) => ShowFound();

    /// <param name="Loads">null: первого кадра ещё не было.</param>
    private sealed record Picture(StartupReport Report, StartupLoads? Loads);
}
