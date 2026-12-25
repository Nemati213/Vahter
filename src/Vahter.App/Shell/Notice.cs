using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Одна полоса сообщения вверху окна.</summary>
public sealed partial class Notice : ObservableObject
{
    /// <summary>Диктору пора прочитать сообщение.</summary>
    public event Action<string>? Announced;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    [ObservableProperty]
    public partial InfoBarSeverity Severity { get; private set; }

    /// <summary>Каждый вызов это новое событие. Даже если текст тот же, диктор читает его ещё раз.</summary>
    public void Show(InfoBarSeverity severity, string message)
    {
        ShowQuietly(severity, message);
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
