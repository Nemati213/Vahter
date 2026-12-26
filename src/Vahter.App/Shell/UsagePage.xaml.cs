using System.Windows.Controls;

namespace Vahter.App.Shell;

public partial class UsagePage : UserControl
{
    public UsagePage()
    {
        InitializeComponent();
        RowFocus = RowFocus.ForPage(this, List);
    }

    internal RowFocus RowFocus { get; }
}
