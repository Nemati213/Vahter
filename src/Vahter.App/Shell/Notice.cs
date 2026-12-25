using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Одна полоса сообщения вверху окна.</summary>
public sealed partial class Notice : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    [ObservableProperty]
    public partial InfoBarSeverity Severity { get; private set; }

    public void Show(InfoBarSeverity severity, string message)
    {
        Severity = severity;
        Message = message;
        IsOpen = true;
    }
}
