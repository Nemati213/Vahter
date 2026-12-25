using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>
/// Светлая или тёмная тема вслед за Windows. Готовый SystemThemeWatcher не подходит:
/// он судит по имени файла темы и для многих тем отвечает неверно.
/// </summary>
internal static class SystemTheme
{
    private const int SettingChanged = 0x001A;
    private const int AccentChanged = 0x0320;

    public static void Apply()
    {
        var theme = SystemParameters.HighContrast ? ApplicationTheme.HighContrast
            : AppsUseLightTheme() ? ApplicationTheme.Light
            : ApplicationTheme.Dark;
        ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, updateAccent: false);
        ApplicationAccentColorManager.ApplySystemAccent();
    }

    public static void Follow(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(OnMessage);
    }

    private static nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == AccentChanged || (message == SettingChanged && NeedsUpdate()))
            Application.Current.Dispatcher.BeginInvoke(Apply);
        return 0;
    }

    /// <summary>Windows шлёт это сообщение по любому поводу, а смена темы перерисовывает всё окно.</summary>
    private static bool NeedsUpdate()
    {
        var current = ApplicationThemeManager.GetAppTheme();
        return SystemParameters.HighContrast != (current == ApplicationTheme.HighContrast)
            || AppsUseLightTheme() != (current == ApplicationTheme.Light);
    }

    private static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not 0;
    }
}
