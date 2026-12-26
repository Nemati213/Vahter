using System.Windows.Controls;
using Vahter.App.ViewModels;

namespace Vahter.App.Shell;

public partial class HistoryPage : UserControl
{
    public HistoryPage()
    {
        InitializeComponent();
        RowFocus = RowFocus.ForPage(this, List);
        Chart.ZoomRequested += time => (DataContext as HistoryViewModel)?.ZoomTo(time);
    }

    internal RowFocus RowFocus { get; }
}
