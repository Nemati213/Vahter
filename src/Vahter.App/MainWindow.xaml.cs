using Vahter.App.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Vahter.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        // Светлая или тёмная тема берётся из настроек Windows и меняется вместе с ними
        SystemThemeWatcher.Watch(this);

        DataContext = viewModel;
        InitializeComponent();
    }
}
