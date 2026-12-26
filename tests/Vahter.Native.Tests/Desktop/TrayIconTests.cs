using System.Runtime.InteropServices;
using Vahter.Core.Desktop;
using Vahter.Native.Desktop;
using Vahter.Tests.Shared;
using Windows.Win32;

namespace Vahter.Native.Tests.Desktop;

/// <summary>
/// Сообщения, которые шлёт проводник, и меню. Всё, что можно увидеть, происходит на скрытом рабочем столе.
/// </summary>
public sealed class TrayIconTests
{
    private const uint KeyDown = 0x0100;
    private const int VirtualKeyEnter = 0x0D;
    private const int VirtualKeyEscape = 0x1B;
    private const int VirtualKeyUp = 0x26;
    private const int VirtualKeyDown = 0x28;

    [Theory]
    [InlineData(PInvoke.NIN_SELECT)]
    [InlineData(TrayIcon.KeySelect)]
    [InlineData(PInvoke.NIN_BALLOONUSERCLICK)]
    public void Click_key_and_notification_open_the_window(uint kind)
    {
        using var icon = new TrayIcon();
        var opened = 0;
        icon.OpenRequested += () => opened++;

        // Старшая половина это номер значка
        SendMessage(icon.Window, TrayIcon.CallbackMessage, 0, (1 << 16) | (nint)kind);
        Assert.Equal(1, opened);

        SendMessage(icon.Window, TrayIcon.CallbackMessage, 0, (1 << 16) | (nint)PInvoke.WM_APP);
        Assert.Equal(1, opened);
    }

    [Theory]
    [InlineData(VirtualKeyDown, "Открыть")]
    [InlineData(VirtualKeyUp, "Выход")]
    public void Menu_does_what_is_written_in_it(int arrow, string expected) => OnHiddenDesktop(() =>
    {
        using var icon = new TrayIcon();
        var chosen = new List<string>();
        icon.OpenRequested += () => chosen.Add("Открыть");
        icon.ExitRequested += () => chosen.Add("Выход");

        // Панели задач на этом столе нет: поставить значок нельзя, и это обычный ответ, а не сбой
        Assert.False(icon.TryShow(new TrayTexts("Vahter", "Открыть", "Выход")));

        // Меню само разбирает очередь, поэтому клавиши ждут его в ней заранее. Стрелка вниз берёт первый пункт, вверх последний
        PostMessage(icon.Window, KeyDown, arrow, 0);
        PostMessage(icon.Window, KeyDown, VirtualKeyEnter, 0);
        SendMessage(icon.Window, TrayIcon.CallbackMessage, 0, (1 << 16) | (nint)PInvoke.WM_CONTEXTMENU);
        Assert.Equal([expected], chosen);

        // Esc закрывает меню и ничего не выбирает, а открыть его можно и второй раз
        PostMessage(icon.Window, KeyDown, VirtualKeyEscape, 0);
        SendMessage(icon.Window, TrayIcon.CallbackMessage, 0, (1 << 16) | (nint)PInvoke.WM_CONTEXTMENU);
        Assert.Equal([expected], chosen);
    });

    [Fact]
    public void Restarted_explorer_takes_the_icon_away()
    {
        using var icon = new TrayIcon();
        var vanished = 0;
        icon.Vanished += () => vanished++;
        SendMessage(icon.Window, icon.TaskbarCreated, 0, 0);

        Assert.Equal(1, vanished);
        Assert.False(icon.IsShown);
    }

    [Fact]
    public void Icon_is_released_once_and_from_any_thread()
    {
        var icon = new TrayIcon();
        var window = icon.Window;
        Assert.True(IsWindow(window));
        icon.Dispose();
        icon.Dispose();
        Assert.False(IsWindow(window));

        var other = new TrayIcon();
        var thread = new Thread(other.Dispose);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.False(other.IsShown);
    }

    private static void OnHiddenDesktop(Action test)
    {
        using var desktop = new HiddenDesktop();
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(() =>
        {
            desktop.Enter();
            test();
        }));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Меню не закрылось");
        Assert.Null(error);
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
}
