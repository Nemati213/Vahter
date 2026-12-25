using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Всё, что меняется на экране за один раз.</summary>
public sealed record ScreenFrame(
    MonitorFrame Source,
    TreeQuery Query,
    IReadOnlyList<RowData>? Processes,
    IReadOnlyList<ProgramData>? Programs);

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const long HoldMilliseconds = 3000;

    // Кадры приходят раз в секунду или в пять, поэтому между чистками всегда меньше минуты
    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(5);

    private readonly IProcessMonitor _monitor;
    private readonly IProcessDescriber _describer;
    private readonly ISuspendedProcessStore _suspended;
    private readonly ProcessActions _actions;
    private readonly IUiThread _ui;
    private readonly TimeProvider _time;
    private readonly ProcessTreeLayout _layout;
    private readonly FramePump<ScreenFrame> _pump;
    private readonly MergedRows<ProcessKey, RowData, ProcessRow> _processes;
    private readonly MergedRows<string, ProgramData, ProgramRow> _programs;

    // Пишет поток интерфейса, читает фоновая сборка кадра. Каждое поле подменяется целиком
    private volatile MonitorFrame? _frame;
    private volatile TreeQuery _query = TreeQuery.Default;
    private volatile ImmutableHashSet<ProcessKey> _frozen = [];
    private volatile bool _isActive = true;
    private volatile bool _programsShown;
    private long _holdUntil;

    // Только для потока, который приносит кадры
    private long? _prunedAt;

    private ProcessTree _tree = ProcessTree.Empty;
    private SortOrder _programSort = new(SortColumn.Resident, Descending: true);
    private ProcessKey? _selectedKey;
    private string? _selectedProgramId;
    private bool _isApplying;
    private bool _hasStarted;
    private IReadOnlyList<SuspendedProcess> _leftovers = [];

    public MainWindowViewModel(
        IProcessMonitor monitor,
        IProcessDescriber describer,
        ISuspendedProcessStore suspended,
        ProcessActions actions,
        IIconLoader icons,
        Notice notice,
        IUiThread ui,
        TimeProvider time)
    {
        _monitor = monitor;
        _describer = describer;
        _suspended = suspended;
        _actions = actions;
        _ui = ui;
        _time = time;
        Notice = notice;
        Memory = new MemoryViewModel(time);
        _layout = new ProcessTreeLayout(key => _describer.Describe(key).ImagePath, key => _frozen.Contains(key));
        _processes = new(data => data.Key, key => new ProcessRow(key, icons));
        _programs = new(data => data.Program.Id, id => new ProgramRow(id, icons));
        _pump = new FramePump<ScreenFrame>(Build, Apply, OnCaptureFailed, ui);
        Priorities =
        [
            Choice(Strings.PriorityHigh, ProcessPriority.High),
            Choice(Strings.PriorityAboveNormal, ProcessPriority.AboveNormal),
            Choice(Strings.PriorityNormal, ProcessPriority.Normal),
            Choice(Strings.PriorityBelowNormal, ProcessPriority.BelowNormal),
            Choice(Strings.PriorityIdle, ProcessPriority.Idle),
        ];

        _monitor.FrameReady += OnFrameReady;
        _monitor.CaptureFailed += OnCaptureFailed;
    }

    /// <summary>true перед обновлением списка, false после: окно возвращает фокус на место.</summary>
    public event Action<bool>? RowsChanging;

    /// <summary>Строку надо показать, даже если она за краем списка.</summary>
    public event Action<object>? RevealRequested;

    public ObservableCollection<ProcessRow> Processes => _processes.Rows;

    public ObservableCollection<ProgramRow> Programs => _programs.Rows;

    public MemoryViewModel Memory { get; }

    public Notice Notice { get; }

    public Notice Leftovers { get; } = new();

    public IReadOnlyList<PriorityChoice> Priorities { get; }

    public SortOrder CurrentSort => IsProgramsPage ? _programSort : _query.Sort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgramsPage), nameof(PageTitle))]
    public partial int PageIndex { get; set; }

    public bool HasSelection => Selected is not null;

    public bool IsProgramsPage => PageIndex == 1;

    public string PageTitle => IsProgramsPage ? Strings.PagePrograms : Strings.PageProcesses;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = Strings.FirstFramePending;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(KillCommand), nameof(KillTreeCommand), nameof(ToggleFreezeCommand), nameof(ChooseCoresCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ProcessRow? Selected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(KillTreeCommand), nameof(ShowInTreeCommand))]
    public partial ProgramRow? SelectedProgram { get; set; }

    [ObservableProperty]
    public partial string FreezeText { get; private set; } = Strings.Suspend;

    public void Start() => _monitor.Start(ActiveInterval);

    /// <summary>Свёрнутое окно ничего не рисует, но следит за памятью.</summary>
    public void SetActive(bool isActive)
    {
        if (_isActive == isActive)
            return;

        _isActive = isActive;
        _monitor.SetInterval(isActive ? ActiveInterval : HiddenInterval);
        if (isActive)
        {
            _pump.Request();
            _monitor.RequestRefresh();
        }
    }

    /// <summary>Человек водит мышью или жмёт клавиши: пусть строки пока стоят на месте.</summary>
    public void HoldOrder() => Interlocked.Exchange(ref _holdUntil, Environment.TickCount64 + HoldMilliseconds);

    public void SortBy(SortColumn column)
    {
        if (IsProgramsPage)
            _programSort = _programSort.Toggle(column);
        else
            _query = _query with { Sort = _query.Sort.Toggle(column) };
        _pump.Request();
    }

    public void Toggle(ProcessRow row)
    {
        var expanded = _query.Expanded;
        _query = _query with { Expanded = expanded.Contains(row.Key) ? expanded.Remove(row.Key) : expanded.Add(row.Key) };
        _pump.Request();
    }

    /// <summary>Вправо: раскрыть, а раскрытую ветку пройти к первому ребёнку.</summary>
    public void MoveRight()
    {
        if (Selected is not { HasChildren: true } row)
            return;
        if (row.IsExpanded)
            Reveal(Processes[Processes.IndexOf(row) + 1]);
        else
            Toggle(row);
    }

    /// <summary>Влево: свернуть, а от свёрнутой строки перейти к родителю.</summary>
    public void MoveLeft()
    {
        if (Selected is not { } row)
            return;
        if (row.IsExpanded)
        {
            Toggle(row);
            return;
        }

        for (var i = Processes.IndexOf(row) - 1; i >= 0; i--)
        {
            if (Processes[i].Level < row.Level)
            {
                Reveal(Processes[i]);
                return;
            }
        }
    }

    /// <summary>Меню открылось: отметить приоритет, который у процесса сейчас.</summary>
    public async Task MarkPriorityAsync()
    {
        foreach (var choice in Priorities)
            choice.IsCurrent = false;
        if (Selected is not { } row)
            return;

        var current = await _actions.GetPriorityAsync(row.Key);

        // Пока читали, могли выбрать другой процесс
        if (Selected?.Key != row.Key)
            return;
        foreach (var choice in Priorities)
            choice.IsCurrent = choice.Priority == current;
    }

    public void Dispose()
    {
        _monitor.FrameReady -= OnFrameReady;
        _monitor.CaptureFailed -= OnCaptureFailed;
    }

    [RelayCommand(CanExecute = nameof(HasProcess))]
    private Task KillAsync() => Selected is { } row ? _actions.KillAsync(row.Key, row.ImageName) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasTarget))]
    private Task KillTreeAsync() => (IsProgramsPage, SelectedProgram, Selected) switch
    {
        (true, { } program, _) => _actions.KillTreeAsync(program.Roots, program.NameText),
        (false, _, { } row) => _actions.KillTreeAsync([row.Key], row.ImageName),
        _ => Task.CompletedTask,
    };

    [RelayCommand(CanExecute = nameof(HasProcess))]
    private Task ToggleFreezeAsync() => Selected switch
    {
        null => Task.CompletedTask,
        { IsFrozen: true } row => _actions.ResumeAsync(row.Key, row.ImageName),
        var row => _actions.SuspendAsync(row.Key, row.ImageName),
    };

    [RelayCommand(CanExecute = nameof(HasProcess))]
    private Task ChooseCoresAsync() =>
        Selected is { } row ? _actions.ChooseCoresAsync(row.Key, row.ImageName) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(HasProgram))]
    private void ShowInTree()
    {
        if (SelectedProgram is not { Roots.Count: > 0 } program || !_tree.TryGet(program.Roots[0], out var node))
            return;

        var expanded = _query.Expanded;
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            expanded = expanded.Add(parent.Key);
        _query = _query with { Expanded = expanded, Search = "" };
        _selectedKey = node.Key;
        SearchText = "";
        PageIndex = 0;
        _pump.Request();
    }

    /// <summary>Открывает «Программы» на том, кто занял больше всех памяти.</summary>
    [RelayCommand]
    private void ShowCulprit()
    {
        _selectedProgramId = Memory.CulpritId;
        SearchText = "";
        PageIndex = 1;
        _pump.Request();
    }

    [RelayCommand]
    private async Task ResumeLeftoversAsync()
    {
        Leftovers.IsOpen = false;
        foreach (var process in _leftovers)
            await _actions.ResumeAsync(process.Key, process.ImageName);
    }

    private bool HasProcess() => !IsProgramsPage && Selected is not null;

    private bool HasProgram() => IsProgramsPage && SelectedProgram is not null;

    private bool HasTarget() => HasProcess() || HasProgram();

    private PriorityChoice Choice(string text, ProcessPriority priority) => new(priority, text, new AsyncRelayCommand(() =>
        Selected is { } row ? _actions.SetPriorityAsync(row.Key, row.ImageName, priority) : Task.CompletedTask));

    partial void OnPageIndexChanged(int value)
    {
        _programsShown = value == 1;
        KillCommand.NotifyCanExecuteChanged();
        KillTreeCommand.NotifyCanExecuteChanged();
        ToggleFreezeCommand.NotifyCanExecuteChanged();
        ChooseCoresCommand.NotifyCanExecuteChanged();
        ShowInTreeCommand.NotifyCanExecuteChanged();
        _pump.Request();
    }

    partial void OnSearchTextChanged(string value)
    {
        _query = _query with { Search = value.Trim() };
        _pump.Request();
    }

    partial void OnSelectedChanged(ProcessRow? value)
    {
        // Список сам сбрасывает выделение, когда строка уходит. Помним ключ: строка может вернуться
        if (!_isApplying)
            _selectedKey = value?.Key;
        FreezeText = value is { IsFrozen: true } ? Strings.Resume : Strings.Suspend;
    }

    partial void OnSelectedProgramChanged(ProgramRow? value)
    {
        if (!_isApplying)
            _selectedProgramId = value?.Key;
    }

    private void Reveal(ProcessRow row)
    {
        Selected = row;
        RevealRequested?.Invoke(row);
    }

    private void OnFrameReady(MonitorFrame frame)
    {
        PruneSuspended(frame);
        _frame = frame;
        if (_isActive)
            _pump.Request();
    }

    /// <summary>Убирает из списка замороженных тех, кто уже закрылся. Работает и при свёрнутом окне.</summary>
    private void PruneSuspended(MonitorFrame frame)
    {
        if (_prunedAt is { } last && _time.GetElapsedTime(last) < PruneInterval)
            return;

        _prunedAt = _time.GetTimestamp();
        _suspended.Prune(new ProcessSnapshot(frame.CapturedAtUtc, _prunedAt.Value, [.. frame.Tree.All.Select(node => node.Sample)]));
    }

    private void OnCaptureFailed(Exception error) => OnCaptureFailed();

    private void OnCaptureFailed() => _ui.Post(() => Notice.Show(InfoBarSeverity.Warning, Strings.CaptureFailed));

    private ScreenFrame? Build()
    {
        if (_frame is not { } frame || !_isActive)
            return null;

        _frozen = [.. _suspended.GetAll().Select(process => process.Key)];
        var query = _query with { HoldOrder = Environment.TickCount64 < Interlocked.Read(ref _holdUntil) };
        return _programsShown
            ? new ScreenFrame(frame, query, null, BuildPrograms(frame, query.Search))
            : new ScreenFrame(frame, query, _layout.Build(frame.Tree, query), null);
    }

    private List<ProgramData> BuildPrograms(MonitorFrame frame, string search)
    {
        var sort = _programSort;
        var programs = frame.Programs.Where(program => program.ImageName.Contains(search, StringComparison.OrdinalIgnoreCase));
        Func<ProgramSummary, IComparable> by = sort.Column switch
        {
            SortColumn.Cpu => program => program.Total.CpuPercent,
            SortColumn.Io => program => program.Total.IoBytesPerSecond,
            SortColumn.Resident => program => program.Total.WorkingSetBytes,
            SortColumn.Committed => program => program.Total.PrivateBytes,
            SortColumn.Count => program => program.ProcessCount,
            _ => program => program.ImageName,
        };
        var ordered = sort.Descending ? programs.OrderByDescending(by) : programs.OrderBy(by);
        return [.. ordered.ThenBy(program => program.Id, StringComparer.Ordinal)
            .Select(program => new ProgramData(program, _describer.Describe(program.Roots[0]).ImagePath))];
    }

    private void Apply(ScreenFrame frame)
    {
        _tree = frame.Source.Tree;
        if (!_hasStarted)
        {
            _hasStarted = true;
            OfferLeftovers();
        }

        RowsChanging?.Invoke(true);
        _isApplying = true;
        if (frame.Processes is not null)
        {
            _processes.Apply(frame.Processes);
            var isReturning = Selected is null;
            Selected = _selectedKey is { } key ? _processes.Find(key) : null;
            FreezeText = Selected is { IsFrozen: true } ? Strings.Resume : Strings.Suspend;
            EmptyText = Processes.Count > 0 ? "" : Format.Text(Strings.SearchEmpty, frame.Query.Search);
            if (isReturning && Selected is not null)
                RevealRequested?.Invoke(Selected);
        }

        if (frame.Programs is not null)
        {
            _programs.Apply(frame.Programs);
            var isReturning = SelectedProgram is null;
            SelectedProgram = _selectedProgramId is { } id ? _programs.Find(id) : null;
            EmptyText = Programs.Count > 0 ? "" : Format.Text(Strings.SearchEmpty, frame.Query.Search);
            if (isReturning && SelectedProgram is not null)
                RevealRequested?.Invoke(SelectedProgram);
        }

        _isApplying = false;
        RowsChanging?.Invoke(false);
        Memory.Update(frame.Source.Memory, frame.Source.Pressure);
    }

    /// <summary>«Вахтер» упал или был закрыт, а процессы так и стоят.</summary>
    private void OfferLeftovers()
    {
        _leftovers = [.. _suspended.GetAll().Where(process => _tree.Contains(process.Key))];
        if (_leftovers.Count > 0)
        {
            Leftovers.Show(InfoBarSeverity.Warning,
                Format.Text(Strings.FrozenLeft, string.Join(", ", _leftovers.Select(process => process.ImageName))));
        }

        // Почти все программы человека лежат под Проводником: без раскрытия список выглядит пустым
        var shells = _tree.All.Where(node => node.Sample.ImageName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
        _query = _query with { Expanded = _query.Expanded.Union(shells.Select(node => node.Key)) };
        _pump.Request();
    }
}
