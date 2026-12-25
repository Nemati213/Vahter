using System.Windows;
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
    private bool _wasListFocused;

    public MainWindow(MainWindowViewModel viewModel, ContentDialogs dialogs, IconLoader icons)
    {
        _model = viewModel;
        _icons = icons;
        DataContext = viewModel;
        InitializeComponent();

        dialogs.Host = DialogHost;
        viewModel.RowsChanging += KeepFocus;
        viewModel.RevealRequested += row => ActiveList.ScrollIntoView(row);
        StateChanged += (_, _) => viewModel.SetActive(WindowState != WindowState.Minimized);
        Loaded += (_, _) => viewModel.Start();

        // Обе страницы начинают с одного порядка
        MarkSort(ProcessList);
        MarkSort(ProgramList);
    }

    private System.Windows.Controls.ListView ActiveList => _model.IsProgramsPage ? ProgramList : ProcessList;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _icons.PixelSize = (int)Math.Round(IconSize * VisualTreeHelper.GetDpi(this).DpiScaleX);
        SystemTheme.Follow(this);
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
