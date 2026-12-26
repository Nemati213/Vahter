using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Desktop;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Настройки. Автозагрузку могли изменить и в самой Windows, поэтому она читается при каждом открытии страницы.</summary>
public sealed partial class SettingsViewModel(IAutostart autostart, Notice notice) : ObservableObject
{
    private bool _isReading;

    [ObservableProperty]
    public partial bool IsAutostart { get; set; }

    /// <summary>Почему флажок не значит того, чего от него ждут. Пусто, если всё просто.</summary>
    [ObservableProperty]
    public partial string AutostartNote { get; private set; } = "";

    public void Refresh()
    {
        var state = autostart.Read();
        _isReading = true;
        IsAutostart = state is AutostartState.On or AutostartState.BlockedInWindows;
        _isReading = false;
        AutostartNote = state switch
        {
            AutostartState.BlockedInWindows => Strings.AutostartBlocked,
            AutostartState.AnotherCopy => Strings.AutostartAnotherCopy,
            _ => "",
        };
    }

    partial void OnIsAutostartChanged(bool value)
    {
        if (_isReading)
            return;

        if (!autostart.TrySet(value))
            notice.Show(InfoBarSeverity.Error, Strings.AutostartFailed);

        // Показываем то, что вышло на самом деле, а не то, что нажали
        Refresh();
    }
}
