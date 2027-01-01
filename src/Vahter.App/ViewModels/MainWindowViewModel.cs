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
using Vahter.Core.Rules;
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
    private const int ProgramsPage = 1;
    private const int HistoryPage = 2;
    private const int UsagePage = 3;
    private const int RulesPage = 4;
    private const int StartupPage = 5;
    private const int SettingsPage = 6;
    private const long HoldMilliseconds = 3000;

    // Кадры приходят раз в секунду или в пять, поэтому между чистками всегда меньше минуты
    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ActiveInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(5);

    private readonly IProcessMonitor _monitor;
    private readonly IProcessDescriber _describer;
    private readonly ISuspendedProcessStore _suspended;
    private readonly ProcessActions _actions;
    private readonly LaunchGuard _guard;
    private readonly IUiThread _ui;
    private readonly TimeProvider _time;
    private readonly ProcessTreeLayout _layout;
    private readonly ProgramLayout _programLayout;
    private readonly FramePump<ScreenFrame> _pump;
    private readonly MergedRows<ProcessKey, RowData, ProcessRow> _processes;
    private readonly MergedRows<string, ProgramData, ProgramRow> _programs;

    // Пишет поток интерфейса, читает фоновая сборка кадра. Каждое поле подменяется целиком
    private volatile MonitorFrame? _frame;
    private volatile TreeQuery _query = TreeQuery.Default;
    private volatile IReadOnlyDictionary<ProcessKey, FreezeState> _frozen = ImmutableDictionary<ProcessKey, FreezeState>.Empty;
    private volatile bool _isActive = true;
    private volatile int _shownPage;
    private long _holdUntil;

    // Только для потока, который приносит кадры
    private long? _prunedAt;

    private ProcessTree _tree = ProcessTree.Empty;
    private SortOrder _programSort = new(SortColumn.Resident, Descending: true);
    private ProcessKey? _selectedKey;
    private string? _selectedProgramId;
    private bool _isApplying;
    private (string Program, bool IsOn)? _askedEco;
    private bool _hasStarted;

    // Человек попросил показать выбранную строку, а кадр с ней ещё не пришёл
    private bool _isRevealing;

    // Последний кадр перед сбоем. Пока на экране он, сбой не прошёл
    private MonitorFrame? _lastGoodFrame;
    private bool _isCaptureFailing;
    private IReadOnlyList<SuspendedProcess> _leftovers = [];

    public MainWindowViewModel(
        IProcessMonitor monitor,
        IProcessDescriber describer,
        ISuspendedProcessStore suspended,
        ProcessActions actions,
        EcoKeeper eco,
        LaunchGuard guard,
        HistoryViewModel history,
        UsageViewModel usage,
        RulesViewModel rules,
        StartupViewModel startup,
        SettingsViewModel settings,
        IIconLoader icons,
        Notice notice,
        IUiThread ui,
        TimeProvider time)
    {
        _monitor = monitor;
        _describer = describer;
        _suspended = suspended;
        _actions = actions;
        _guard = guard;
        _ui = ui;
        _time = time;
        History = history;
        Usage = usage;
        Rules = rules;
        Startup = startup;
        Settings = settings;
        Notice = notice;
        Memory = new MemoryViewModel(time);
        _layout = new ProcessTreeLayout(PathOf, key => _frozen.GetValueOrDefault(key));
        _programLayout = new ProgramLayout(PathOf, eco.IsOn);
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

    /// <summary>Строку надо показать, даже если она за краем списка. true: по просьбе человека, фокус идёт туда же.</summary>
    public event Action<object, bool>? RevealRequested;

    public ObservableCollection<ProcessRow> Processes => _processes.Rows;

    public ObservableCollection<ProgramRow> Programs => _programs.Rows;

    public MemoryViewModel Memory { get; }

    public HistoryViewModel History { get; }

    public UsageViewModel Usage { get; }

    public RulesViewModel Rules { get; }

    public StartupViewModel Startup { get; }

    public SettingsViewModel Settings { get; }

    public Notice Notice { get; }

    public Notice Leftovers { get; } = new();

    /// <summary>Своя полоса: сбой сбора не должен затирать итог действия.</summary>
    public Notice CaptureProblem { get; } = new();

    public IReadOnlyList<PriorityChoice> Priorities { get; }

    public SortOrder CurrentSort => IsProgramsPage ? _programSort : _query.Sort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListPage), nameof(IsProcessesPage), nameof(IsProgramsPage), nameof(IsHistoryPage), nameof(IsUsagePage), nameof(IsRulesPage), nameof(IsStartupPage), nameof(IsSettingsPage), nameof(PageTitle))]
    public partial int PageIndex { get; set; }

    public bool HasSelection => Selected is not null;

    /// <summary>Страница со списком живых процессов.</summary>
    public bool IsListPage => !HasNoList(PageIndex);

    public bool IsProcessesPage => IsListPage && !IsProgramsPage;

    public bool IsProgramsPage => PageIndex == ProgramsPage;

    public bool IsHistoryPage => PageIndex == HistoryPage;

    public bool IsUsagePage => PageIndex == UsagePage;

    public bool IsRulesPage => PageIndex == RulesPage;

    public bool IsStartupPage => PageIndex == StartupPage;

    public bool IsSettingsPage => PageIndex == SettingsPage;

    public string PageTitle => PageIndex switch
    {
        ProgramsPage => Strings.PagePrograms,
        HistoryPage => Strings.PageHistory,
        UsagePage => Strings.PageUsage,
        RulesPage => Strings.PageRules,
        StartupPage => Strings.PageStartup,
        SettingsPage => Strings.PageSettings,
        _ => Strings.PageProcesses,
    };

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
    [NotifyPropertyChangedFor(nameof(HasSelectedProgram), nameof(IsEco))]
    public partial ProgramRow? SelectedProgram { get; set; }

    public bool HasSelectedProgram => SelectedProgram is not null;

    /// <summary>Экономичный режим выбранной программы. Флажок только просит, а показывает то, что вышло.</summary>
    public bool IsEco
    {
        get => SelectedProgram is { } program && (_askedEco is { } asked && asked.Program == program.Key ? asked.IsOn : program.IsEco);
        set
        {
            if (SelectedProgram is { } program && value != IsEco)
                _ = TurnEcoAsync(program, value);
        }
    }

    [ObservableProperty]
    public partial string FreezeText { get; private set; } = Strings.Suspend;

    /// <summary>Выбран процесс, замороженный частично.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SuspendRestCommand))]
    public partial bool CanSuspendRest { get; private set; }

    public void Start() => _monitor.Start(ActiveInterval);

    /// <summary>
    /// Свёрнутое или спрятанное к часам окно ничего не рисует, но следит за памятью. Ради запрета запуска смотрит так же часто,
    /// как открытое: иначе запрещённая программа работала бы до пяти секунд.
    /// </summary>
    public void SetActive(bool isActive)
    {
        if (_isActive == isActive)
            return;

        _isActive = isActive;
        _monitor.SetInterval(isActive || _guard.IsNeeded ? ActiveInterval : HiddenInterval);
        ShowOtherPages();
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
        // При поиске раскрыто всё найденное, и перемена всплыла бы только потом
        if (_query.Search.Length > 0)
            return;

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
        if (row.IsExpanded && _query.Search.Length == 0)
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

    [RelayCommand(CanExecute = nameof(CanSuspendRest))]
    private Task SuspendRestAsync() =>
        Selected is { } row ? _actions.SuspendRestAsync(row.Key, row.ImageName) : Task.CompletedTask;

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
        _isRevealing = true;
        SearchText = "";
        PageIndex = 0;
        _pump.Request();
    }

    /// <summary>Открывает «Программы» на том, кто занял больше всех памяти.</summary>
    [RelayCommand]
    private void ShowCulprit()
    {
        _selectedProgramId = Memory.CulpritId;
        _isRevealing = _selectedProgramId is not null;
        SearchText = "";
        PageIndex = ProgramsPage;
        _pump.Request();
    }

    [RelayCommand]
    private async Task ResumeLeftoversAsync()
    {
        Leftovers.IsOpen = false;
        foreach (var process in _leftovers)
            await _actions.ResumeAsync(process.Key, process.ImageName);
    }

    private async Task TurnEcoAsync(ProgramRow program, bool isOn)
    {
        // Пока режим меняется, строка ещё прежняя, и флажок на миг отскочил бы назад
        _askedEco = (program.Key, isOn);
        try
        {
            program.ShowEco(await _actions.TurnEcoAsync(program.Key, program.NameText, isOn));
        }
        finally
        {
            _askedEco = null;
            OnPropertyChanged(nameof(IsEco));
            _pump.Request();
        }
    }

    private static bool HasNoList(int page) => page is HistoryPage or UsagePage or RulesPage or StartupPage or SettingsPage;

    /// <summary>Страницы, которые спрашивают службу, диск или реестр, только пока они на экране.</summary>
    private void ShowOtherPages()
    {
        History.SetShown(_isActive && IsHistoryPage);
        Usage.SetShown(_isActive && IsUsagePage);
        Rules.SetShown(_isActive && IsRulesPage);
        Startup.SetShown(_isActive && IsStartupPage);
        if (_isActive && IsSettingsPage)
            Settings.Refresh();
    }

    private string? PathOf(ProcessKey key) => _describer.Describe(key).ImagePath;

    private bool HasProcess() => IsProcessesPage && Selected is not null;

    private bool HasProgram() => IsProgramsPage && SelectedProgram is not null;

    private bool HasTarget() => HasProcess() || HasProgram();

    private PriorityChoice Choice(string text, ProcessPriority priority) => new(priority, text, new AsyncRelayCommand(() =>
        Selected is { } row ? _actions.SetPriorityAsync(row.Key, row.ImageName, priority) : Task.CompletedTask));

    partial void OnPageIndexChanged(int value)
    {
        _shownPage = value;
        ShowOtherPages();
        ShowFreeze();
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
        History.Search = _query.Search;
        Usage.Search = _query.Search;
        Rules.Search = _query.Search;
        Startup.Search = _query.Search;
        _pump.Request();
    }

    partial void OnSelectedChanged(ProcessRow? value)
    {
        // Список сам сбрасывает выделение, когда строка уходит. Помним ключ: строка может вернуться
        if (!_isApplying)
        {
            _selectedKey = value?.Key;
            _isRevealing = false;
        }

        ShowFreeze();
    }

    partial void OnSelectedProgramChanged(ProgramRow? value)
    {
        if (!_isApplying)
        {
            _selectedProgramId = value?.Key;
            _isRevealing = false;
        }
    }

    /// <summary>Кнопки заморозки говорят о выбранном процессе, а он меняется и сам: в него добавился поток, его разморозили.</summary>
    private void ShowFreeze()
    {
        FreezeText = Selected is { IsFrozen: true } ? Strings.Resume : Strings.Suspend;
        CanSuspendRest = HasProcess() && Selected is { Freeze: FreezeState.Partly };
    }

    private void Reveal(ProcessRow row)
    {
        Selected = row;
        RevealRequested?.Invoke(row, true);
    }

    private void OnFrameReady(MonitorFrame frame)
    {
        PruneSuspended(frame);
        _frame = frame;

        // И при свёрнутом окне: о нехватке памяти надо узнать до того, как его откроют
        _ui.Post(() => Memory.Update(frame.Memory, frame.Pressure));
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

    private void OnCaptureFailed()
    {
        var lastGood = _frame;
        _ui.Post(() =>
        {
            // Попытки идут каждую секунду, а сказать о сбое надо один раз
            if (_isCaptureFailing)
                return;
            _isCaptureFailing = true;
            _lastGoodFrame = lastGood;
            CaptureProblem.Show(InfoBarSeverity.Warning, Strings.CaptureFailed);
        });
    }

    private ScreenFrame? Build()
    {
        if (_frame is not { } frame || !_isActive)
            return null;

        // Списков на экране нет, но дерево нужно и тут: по нему предлагают разморозку после сбоя
        var page = _shownPage;
        if (HasNoList(page))
            return new ScreenFrame(frame, _query, null, null);

        _frozen = _suspended.GetAll().ToDictionary(process => process.Key, frame.Judge);
        var query = _query with { HoldOrder = Environment.TickCount64 < Interlocked.Read(ref _holdUntil) };
        if (page != ProgramsPage)
            return new ScreenFrame(frame, query, _layout.Build(frame.Tree, query), null);

        var programs = new ProgramQuery(query.Search, _programSort, query.HoldOrder);
        return new ScreenFrame(frame, query, null, _programLayout.Build(frame.Programs, frame.Tree, programs));
    }

    private void Apply(ScreenFrame frame)
    {
        _tree = frame.Source.Tree;
        if (!_hasStarted)
        {
            _hasStarted = true;
            OfferLeftovers(frame.Source);
        }

        if (_isCaptureFailing && !ReferenceEquals(frame.Source, _lastGoodFrame))
        {
            _isCaptureFailing = false;
            _lastGoodFrame = null;
            CaptureProblem.IsOpen = false;
        }

        if (frame.Processes is null && frame.Programs is null)
            return;

        // Кадр могли начать собирать до просьбы показать строку: в нём её ветка ещё свёрнута
        var isFresh = frame.Query.Search == _query.Search && ReferenceEquals(frame.Query.Expanded, _query.Expanded);
        RowsChanging?.Invoke(true);
        _isApplying = true;
        if (frame.Processes is not null)
        {
            _processes.Apply(frame.Processes);
            var isReturning = Selected is null;
            Selected = _selectedKey is { } key ? _processes.Find(key) : null;
            ShowFreeze();
            EmptyText = Processes.Count > 0 ? "" : Format.Text(Strings.SearchEmpty, frame.Query.Search);
            RevealSelected(Selected, isReturning, isFresh);
        }

        if (frame.Programs is not null)
        {
            _programs.Apply(frame.Programs);
            var isReturning = SelectedProgram is null;
            SelectedProgram = _selectedProgramId is { } id ? _programs.Find(id) : null;
            OnPropertyChanged(nameof(IsEco));
            EmptyText = Programs.Count > 0 ? "" : Format.Text(Strings.SearchEmpty, frame.Query.Search);
            RevealSelected(SelectedProgram, isReturning, isFresh);
        }

        _isApplying = false;
        RowsChanging?.Invoke(false);
    }

    private void RevealSelected(object? row, bool isReturning, bool isFresh)
    {
        if (row is null)
            return;

        var isAsked = _isRevealing && isFresh;
        if (isAsked)
            _isRevealing = false;
        if (isAsked || isReturning)
            RevealRequested?.Invoke(row, isAsked);
    }

    /// <summary>Vahter упал или был закрыт, а процессы так и стоят.</summary>
    private void OfferLeftovers(MonitorFrame frame)
    {
        _leftovers = [.. _suspended.GetAll().Where(process =>
            _tree.Contains(process.Key) && frame.Judge(process) != FreezeState.ResumedOutside)];
        if (_leftovers.Count > 0)
        {
            Leftovers.Show(InfoBarSeverity.Warning,
                Format.Text(_leftovers.Count == 1 ? Strings.FrozenLeftOne : Strings.FrozenLeft, string.Join(", ", _leftovers.Select(process => process.ImageName))));
        }

        // Почти все программы человека лежат под Проводником: без раскрытия список выглядит пустым
        var shells = _tree.All.Where(node => node.Sample.ImageName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
        _query = _query with { Expanded = _query.Expanded.Union(shells.Select(node => node.Key)) };
        _pump.Request();
    }
}
