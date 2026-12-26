using System.Windows.Controls;
using System.Windows.Input;
using Vahter.App.ViewModels;

namespace Vahter.App.Shell;

public partial class HistoryPage : UserControl
{
    public HistoryPage()
    {
        InitializeComponent();
        RowFocus = new RowFocus(List);
        Chart.ZoomRequested += time => (DataContext as HistoryViewModel)?.ZoomTo(time);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is HistoryViewModel old)
                old.RowsChanging -= KeepFocus;
            if (e.NewValue is HistoryViewModel model)
                model.RowsChanging += KeepFocus;
        };
    }

    internal RowFocus RowFocus { get; }

    private void KeepFocus(bool isStarting)
    {
        if (isStarting)
            RowFocus.BeforeChange();
        else
            RowFocus.AfterChange();
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
            RowFocus.BeforeArrow();
    }
}
