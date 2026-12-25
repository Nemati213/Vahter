using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WindowsTheme = Wpf.Ui.Appearance.SystemTheme;

namespace Vahter.App.Shell;

/// <summary>
/// Светлая, тёмная или контрастная тема вслед за Windows. Готовый SystemThemeWatcher не подходит:
/// он судит по имени файла темы и для многих тем отвечает неверно.
/// </summary>
internal static class SystemTheme
{
    private const int SettingChanged = 0x001A;
    private const int AccentChanged = 0x0320;

    private static Look _shown;

    public static void Apply()
    {
        // WPF-UI выбирает цвета контрастной темы по своему кэшу, а обновляет его только после этого
        _shown = GetLook();
        ApplicationThemeManager.Apply(_shown.Theme, WindowBackdropType.Mica, updateAccent: false);
        ApplicationAccentColorManager.ApplySystemAccent();
    }

    public static void Follow(Window window)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(OnMessage);
    }

    /// <param name="windowsTheme">Имеет значение только для контрастной темы: их несколько.</param>
    internal static Look Choose(bool isHighContrast, bool isLight, WindowsTheme windowsTheme) =>
        isHighContrast ? new Look(ApplicationTheme.HighContrast, windowsTheme)
        : new Look(isLight ? ApplicationTheme.Light : ApplicationTheme.Dark, WindowsTheme.Unknown);

    private static nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Не сразу: WPF узнаёт о новых настройках из такого же сообщения, и оно может прийти позже этого
        if (message == AccentChanged)
            Application.Current.Dispatcher.BeginInvoke(Apply);
        else if (message == SettingChanged)
            Application.Current.Dispatcher.BeginInvoke(ApplyIfChanged);
        return 0;
    }

    /// <summary>Windows шлёт это сообщение по любому поводу, а смена темы перерисовывает всё окно.</summary>
    private static void ApplyIfChanged()
    {
        if (GetLook() != _shown)
            Apply();
    }

    private static Look GetLook()
    {
        SystemThemeManager.UpdateSystemThemeCache();
        return Choose(SystemParameters.HighContrast, AppsUseLightTheme(), SystemThemeManager.GetCachedSystemTheme());
    }

    private static bool AppsUseLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not 0;
    }

    internal readonly record struct Look(ApplicationTheme Theme, WindowsTheme WindowsTheme);
}
