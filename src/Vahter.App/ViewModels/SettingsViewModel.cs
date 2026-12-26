using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Desktop;
using Vahter.Core.Ipc;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Настройки. Автозагрузку могли изменить и в самой Windows, поэтому она читается при каждом открытии страницы.</summary>
public sealed partial class SettingsViewModel(IAutostart autostart, IServiceClient service, Notice notice) : ObservableObject
{
    private bool _isReading;

    [ObservableProperty]
    public partial bool IsAutostart { get; set; }

    /// <summary>Почему флажок не значит того, чего от него ждут. Пусто, если всё просто.</summary>
    [ObservableProperty]
    public partial string AutostartNote { get; private set; } = "";

    /// <summary>Работает ли служба и разрешены ли ей действия.</summary>
    [ObservableProperty]
    public partial string ServiceText { get; private set; } = "";

    public void Refresh()
    {
        ReadAutostart();
        _ = ReadServiceAsync();
    }

    private void ReadAutostart()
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
        ReadAutostart();
    }

    private async Task ReadServiceAsync()
    {
        var response = await service.SendAsync(new GetStatusRequest(1), CancellationToken.None);
        ServiceText = response is StatusResponse { Status: var status }
            ? status.ActionsEnabled ? Strings.SettingsServiceOn : Strings.SettingsServiceOff
            : ServicePageViewModel.Explain(response);
    }
}
