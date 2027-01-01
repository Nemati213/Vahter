using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Vahter.App.Lists;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Wpf.Ui.Controls;

namespace Vahter.App;

public partial class MainWindow : FluentWindow
{
    private const double IconSize = 16;

    private readonly MainWindowViewModel _model;
    private readonly IconLoader _icons;
    private readonly ExitGuard _exit;
    private readonly RowFocus _processFocus;
    private readonly RowFocus _programFocus;
    private readonly TaskbarAlert _alert;
    private readonly TrayPresence _tray;
    private bool _hasStarted;
    private bool _isHiding;

    // Выбран «Выход», а не крестик
    private bool _isExiting;

    public MainWindow(MainWindowViewModel viewModel, ContentDialogs dialogs, IconLoader icons, ExitGuard exit, TrayPresence tray, RuleAlerts alerts)
    {
        _tray = tray;
        _model = viewModel;
        _icons = icons;
        _exit = exit;
        DataContext = viewModel;
        InitializeComponent();

        _processFocus = new RowFocus(ProcessList);
        _programFocus = new RowFocus(ProgramList);
        _alert = new TaskbarAlert(this);
        dialogs.Host = DialogHost;
        dialogs.Showing += OnDialogShowing;
        viewModel.RowsChanging += KeepFocus;
        viewModel.RevealRequested += Reveal;
        viewModel.Memory.CriticalChanged += OnMemoryCritical;
        StateChanged += OnStateChanged;
        IsVisibleChanged += (_, _) => UpdateActive();
        tray.OpenRequested += BringToFront;
        tray.ExitRequested += Exit;
        tray.Homeless += ReturnToTaskbar;

        // Открытое предупреждение не дало бы приложению закончиться вместе с окном
        Closed += (_, _) => alerts.Dispose();
        Loaded += OnLoaded;
        Application.Current.SessionEnding += (_, _) => _exit.AllowExit();
        foreach (var notice in new[] { viewModel.Memory.Warning, viewModel.Leftovers, viewModel.CaptureProblem, viewModel.Notice })
            notice.Announced += Announce;

        // Обе страницы начинают с одного порядка
        MarkSort(ProcessList);
        MarkSort(ProgramList);
    }

    /// <summary>Запуск вместе с Windows: сразу к часам, окна на экране нет.</summary>
    public void StartHidden()
    {
        // Без окна Windows не работают смена темы и диалог перед выходом
        new WindowInteropHelper(this).EnsureHandle();
        Start();
        UpdateActive();
    }

    /// <summary>Показать окно поверх остальных: щёлкнули по значку или попробовали запустить Vahter ещё раз.</summary>
    public void BringToFront()
    {
        Show();
        Restore();

        // Без этого Windows может только подмигнуть кнопкой на панели задач
        Topmost = true;
        Topmost = false;
        Activate();
    }

    private void Restore()
    {
        if (WindowState == WindowState.Minimized)
            SystemCommands.RestoreWindow(this);
    }

    private System.Windows.Controls.ListView ActiveList => _model.IsProgramsPage ? ProgramList : ProcessList;

    private RowFocus ActiveFocus =>
        _model.IsUsagePage ? UsagePage.RowFocus
        : _model.IsRulesPage ? RulesPage.RowFocus
        : _model.IsStartupPage ? StartupPage.RowFocus
        : _model.IsHistoryPage ? HistoryPage.RowFocus
        : _model.IsProgramsPage ? _programFocus : _processFocus;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SetIconSize(VisualTreeHelper.GetDpi(this));
        SystemTheme.Follow(this);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        ActiveFocus.Leave();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ReturnFocus(focus => focus.ReturnToWindow());
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        // Не прямо здесь: пока окно закрывается, показать его снова нельзя
        if (!_isExiting && !_exit.IsAllowed && _tray.IsShown)
        {
            e.Cancel = true;
            Dispatcher.InvokeAsync(HideToTrayAsync);
        }
        else if (!_exit.CanExitNow)
        {
            e.Cancel = true;
            Dispatcher.InvokeAsync(AskBeforeExitAsync);
        }
    }

    /// <summary>Окно переехало на экран с другим масштабом: прежние значки были бы мутными.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        SetIconSize(newDpi);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    /// <summary>У InfoBar нет своего голоса, поэтому за него говорит окно. Диктора нет, значит нет и peer.</summary>
    private void Announce(string message) => UIElementAutomationPeer.FromElement(this)?.RaiseNotificationEvent(
        AutomationNotificationKind.Other, AutomationNotificationProcessing.All, message, nameof(Notice));

    private void SetIconSize(DpiScale dpi) => _icons.PixelSize = (int)Math.Round(IconSize * dpi.DpiScaleX);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ButtonNames.Apply(this);
        Start();
    }

    /// <summary>Окно, которое начало у часов, загрузится позже, а работа уже идёт.</summary>
    private void Start()
    {
        if (_hasStarted)
            return;

        _hasStarted = true;
        _model.Start();
        _tray.Start();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        ButtonNames.Apply(this);
        UpdateActive();
    }

    private void UpdateActive() => _model.SetActive(IsVisible && WindowState != WindowState.Minimized);

    private void Exit()
    {
        _isExiting = true;
        Close();
    }

    private async Task HideToTrayAsync()
    {
        // Открыт другой вопрос: сначала ответ на него
        if (_isHiding || (!_tray.IsExplained && DialogHost.Content is not null))
            return;

        _isHiding = true;
        try
        {
            if (!_tray.IsExplained)
                Restore();
            var answer = await _tray.AskBeforeHidingAsync();
            if (answer == CloseAnswer.Exit)
                Exit();
            else if (answer == CloseAnswer.Hide && _tray.IsShown)
                Hide();
        }
        finally
        {
            _isHiding = false;
        }
    }

    private async Task AskBeforeExitAsync()
    {
        // У часов или на панели задач вопрос остался бы невидимым
        if (IsVisible)
            Restore();
        else
            BringToFront();

        if (await _exit.AskAsync())
            Close();
        else
            _isExiting = false;
    }

    /// <summary>Значка нет, и вернуть спрятанное окно было бы нечем. Кнопка на панели задач никому не мешает.</summary>
    private void ReturnToTaskbar()
    {
        if (IsVisible)
            return;

        ShowActivated = false;
        WindowState = WindowState.Minimized;
        Show();
        ShowActivated = true;
    }

    /// <summary>Окно само не всплывает: человек может быть занят. Открытому окну хватает полосы сверху.</summary>
    private void OnMemoryCritical(bool isCritical)
    {
        if (!isCritical)
            _alert.Stop();
        else if (!IsVisible)
            Dispatcher.BeginInvoke(() => _tray.WarnAboutMemory(_model.Memory.Warning.Message)); // текст появится сразу после события
        else if (!IsActive)
            _alert.Start();
    }

    private void KeepFocus(bool isStarting) => ActiveFocus.Keep(isStarting);

    private void Reveal(object row, bool isAsked)
    {
        if (isAsked)
            ActiveFocus.GoTo(row);
        else
            ActiveList.ScrollIntoView(row);
    }

    private void OnDialogShowing(bool isStarting)
    {
        if (isStarting)
            ActiveFocus.Leave();
        else
            ReturnFocus(focus => focus.Return());
    }

    /// <summary>После всех: диалог и меню сначала сами возвращают фокус на прежний элемент, а его уже может не быть.</summary>
    private void ReturnFocus(Action<RowFocus> back) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        // Уже открыт следующий диалог, фокус нужен ему
        if (DialogHost.Content is not null)
            return;
        back(_processFocus);
        back(_programFocus);
        back(HistoryPage.RowFocus);
        back(UsagePage.RowFocus);
        back(RulesPage.RowFocus);
        back(StartupPage.RowFocus);
    });

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProcessRow row })
            _model.Toggle(row);
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Tag: SortColumn column })
        {
            _model.SortBy(column);
            MarkSort(ActiveList);
        }
    }

    /// <summary>Стрелка у столбца, по которому сейчас стоит порядок.</summary>
    private void MarkSort(System.Windows.Controls.ListView list)
    {
        var sort = _model.CurrentSort;
        foreach (var column in ((System.Windows.Controls.GridView)list.View).Columns)
        {
            if (column.Header is GridViewColumnHeader header)
                header.ContentStringFormat = !Equals(header.Tag, sort.Column) ? null : sort.Descending ? "{0} ↓" : "{0} ↑";
        }
    }

    private void OnListMouseMove(object sender, MouseEventArgs e) => _model.HoldOrder();

    private void OnMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e) => ActiveFocus.Leave();

    private void OnMenuClosed(object sender, RoutedEventArgs e) => ReturnFocus(focus => focus.Return());

    private void OnMenuOpened(object sender, RoutedEventArgs e) => _model.HoldOrder();

    private void OnProcessMenuOpened(object sender, RoutedEventArgs e)
    {
        _model.HoldOrder();
        _ = _model.MarkPriorityAsync();
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        _model.HoldOrder();
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown)
            ActiveFocus.BeforeArrow();

        switch (e.Key)
        {
            case Key.Delete when Keyboard.Modifiers == ModifierKeys.Shift || _model.IsProgramsPage:
                _model.KillTreeCommand.Execute(null);
                break;
            case Key.Delete:
                _model.KillCommand.Execute(null);
                break;
            case Key.Right when !_model.IsProgramsPage:
                _model.MoveRight();
                break;
            case Key.Left when !_model.IsProgramsPage:
                _model.MoveLeft();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            _model.SearchText = "";
    }

    private void OnPriorityClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button || _model.Selected is null)
            return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
