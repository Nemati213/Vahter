using System.Windows.Controls;
using Vahter.App.ViewModels;

namespace Vahter.App.Shell;

public partial class RulesPage : UserControl
{
    public RulesPage()
    {
        InitializeComponent();
        RowFocus = RowFocus.ForPage(this, List);
        ProgramBox.DropDownOpened += (_, _) => (DataContext as RulesViewModel)?.RefreshPrograms();
    }

    internal RowFocus RowFocus { get; }
}
