using System.Windows.Controls;

namespace Vahter.App.Shell;

public partial class StartupPage : UserControl
{
    public StartupPage()
    {
        InitializeComponent();
        RowFocus = RowFocus.ForPage(this, List);
    }

    internal RowFocus RowFocus { get; }
}
