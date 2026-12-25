using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Одна полоса сообщения вверху окна.</summary>
public sealed partial class Notice : ObservableObject
{
    /// <summary>Сообщение новое, и диктору пора его прочитать.</summary>
    public event Action<string>? Announced;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    [ObservableProperty]
    public partial InfoBarSeverity Severity { get; private set; }

    public void Show(InfoBarSeverity severity, string message)
    {
        var isNew = !IsOpen || Severity != severity || Message != message;
        ShowQuietly(severity, message);
        if (isNew)
            Announced?.Invoke(message);
    }

    /// <summary>То же сообщение с новыми цифрами: диктор молчит, иначе он говорил бы каждую секунду.</summary>
    public void ShowQuietly(InfoBarSeverity severity, string message)
    {
        Severity = severity;
        Message = message;
        IsOpen = true;
    }
}
