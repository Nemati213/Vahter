using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    private bool _wasListFocused;

    public MainWindow(MainWindowViewModel viewModel, ContentDialogs dialogs, IconLoader icons, ExitGuard exit)
    {
        _model = viewModel;
        _icons = icons;
        _exit = exit;
        DataContext = viewModel;
        InitializeComponent();

        dialogs.Host = DialogHost;
        viewModel.RowsChanging += KeepFocus;
        viewModel.RevealRequested += row => ActiveList.ScrollIntoView(row);
        StateChanged += (_, _) => viewModel.SetActive(WindowState != WindowState.Minimized);
        Loaded += (_, _) => viewModel.Start();
        Application.Current.SessionEnding += (_, _) => _exit.AllowExit();
        foreach (var notice in new[] { viewModel.Memory.Warning, viewModel.Leftovers, viewModel.Notice })
            notice.Announced += Announce;

        // Обе страницы начинают с одного порядка
        MarkSort(ProcessList);
        MarkSort(ProgramList);
    }

    /// <summary>Показать окно поверх остальных: «Вахтера» попробовали запустить ещё раз.</summary>
    public void BringToFront()
    {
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

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SetIconSize(VisualTreeHelper.GetDpi(this));
        SystemTheme.Follow(this);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _exit.CanExitNow)
            return;

        e.Cancel = true;

        // Свёрнутое окно закрывают с панели задач, и вопрос остался бы невидимым
        Restore();

        // Не сразу: ответ мог прийти, пока окно ещё внутри прошлого закрытия, и второе Close уронило бы приложение
        if (await _exit.AskAsync())
            _ = Dispatcher.BeginInvoke(Close);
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

    /// <summary>Перестановка строки пересоздаёт её элемент, и клавиатурный фокус пропадает.</summary>
    private void KeepFocus(bool isStarting)
    {
        if (isStarting)
        {
            _wasListFocused = ActiveList.IsKeyboardFocusWithin;
            return;
        }

        if (_wasListFocused && Keyboard.FocusedElement is not System.Windows.Controls.ListViewItem
            && ActiveList.SelectedItem is { } selected
            && ActiveList.ItemContainerGenerator.ContainerFromItem(selected) is UIElement row)
        {
            row.Focus();
        }
    }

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

    private void OnMenuOpened(object sender, RoutedEventArgs e) => _model.HoldOrder();

    private void OnProcessMenuOpened(object sender, RoutedEventArgs e)
    {
        _model.HoldOrder();
        _ = _model.MarkPriorityAsync();
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        _model.HoldOrder();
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
