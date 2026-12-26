using System.ComponentModel;
using System.Runtime.InteropServices;
using Vahter.Core.Desktop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Vahter.Native.Desktop;

/// <summary>
/// Значок у часов с системным меню. Создавать и пользоваться в одном потоке, и в нём должна разбираться очередь сообщений.
/// </summary>
/// <remarks>
/// Сообщения приходят своему невидимому окну. Окно обычное, а не «только для сообщений»: таким Windows не рассказывает,
/// что проводник перезапустился.
/// </remarks>
public sealed unsafe class TrayIcon : ITrayIcon
{
    internal const uint CallbackMessage = PInvoke.WM_APP + 1;

    /// <summary>Enter или пробел на значке: NIN_SELECT с признаком клавиатуры. Готового имени в CsWin32 нет.</summary>
    internal const uint KeySelect = PInvoke.NIN_SELECT | 1;

    private const uint IconId = 1;
    private const nuint OpenCommand = 1;
    private const nuint ExitCommand = 2;

    // Под этим номером компилятор кладёт в .exe значок приложения
    private const ushort AppIconResource = 32512;

    private readonly string _className = $"Vahter.Tray.{Guid.NewGuid():N}";
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly uint _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
    private readonly HINSTANCE _module;

    // Windows зовёт его, пока живо окно: собрать мусором нельзя
    private readonly WNDPROC _procedure;
    private readonly HWND _window;
    private readonly HICON _icon;
    private readonly bool _ownsIcon;
    private TrayTexts _texts = new("", "", "");
    private bool _isMenuOpen;
    private bool _disposed;

    public TrayIcon()
    {
        _procedure = OnMessage;
        _module = (HINSTANCE)Marshal.GetHINSTANCE(typeof(TrayIcon).Module);
        fixed (char* name = _className)
        {
            var type = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _procedure,
                hInstance = _module,
                lpszClassName = name,
            };
            if (PInvoke.RegisterClassEx(type) == 0)
                throw new Win32Exception();
            _window = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, name, name, default, 0, 0, 0, 0, default, default, _module, null);
        }

        if (_window.IsNull)
            throw new Win32Exception();

        // Запущенному от администратора Vahter это сообщение от проводника иначе не дойдёт
        PInvoke.ChangeWindowMessageFilterEx(_window, _taskbarCreated, WINDOW_MESSAGE_FILTER_ACTION.MSGFLT_ALLOW, null);
        (_icon, _ownsIcon) = LoadAppIcon();
    }

    public event Action? OpenRequested;

    public event Action? ExitRequested;

    public event Action? Vanished;

    public bool IsShown { get; private set; }

    internal nint Window => _window;

    internal uint TaskbarCreated => _taskbarCreated;

    public bool TryShow(TrayTexts texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _texts = texts;
        var data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP
            | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = Cut(texts.Tip, data.szTip.Length);

        // Занятый проводник отвечает «не вышло», хотя значок уже поставил. Тогда получится его изменить
        IsShown = PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, data)
            || PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, data);
        if (!IsShown)
            return false;

        // С этой версии приходят события клавиатуры и место, у которого открывать меню
        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, data);
        return true;
    }

    public void Notify(string title, string text)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        if (!IsShown)
            return;

        var data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_INFO;
        data.szInfoTitle = Cut(title, data.szInfoTitle.Length);
        data.szInfo = Cut(text, data.szInfo.Length);
        data.dwInfoFlags = NOTIFY_ICON_INFOTIP_FLAGS.NIIF_WARNING;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, data);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (IsShown)
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, NewData());
        IsShown = false;

        // Окно может закрыть только его поток. Из другого потока это сделает конец процесса
        if (Environment.CurrentManagedThreadId != _thread)
            return;
        PInvoke.DestroyWindow(_window);
        PInvoke.UnregisterClass(_className, null);
        if (_ownsIcon)
            PInvoke.DestroyIcon(_icon);
    }

    private static string Cut(string text, int size) => text.Length < size ? text : string.Concat(text.AsSpan(0, size - 2), "…");

    /// <summary>Значок из своего .exe в размере, который нужен панели задач.</summary>
    private static (HICON Icon, bool IsOwned) LoadAppIcon()
    {
        var own = PInvoke.LoadImage(
            (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null),
            (PCWSTR)(char*)AppIconResource,
            GDI_IMAGE_TYPE.IMAGE_ICON,
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSMICON),
            PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSMICON),
            IMAGE_FLAGS.LR_DEFAULTCOLOR);
        return own.IsNull ? (PInvoke.LoadIcon(default, PInvoke.IDI_APPLICATION), false) : ((HICON)own.Value, true);
    }

    private NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _window,
        uID = IconId,
    };

    private LRESULT OnMessage(HWND window, uint message, WPARAM wParam, LPARAM lParam)
    {
        if (message == CallbackMessage)
        {
            switch ((uint)(lParam.Value & 0xFFFF))
            {
                case PInvoke.NIN_SELECT or KeySelect or PInvoke.NIN_BALLOONUSERCLICK:
                    OpenRequested?.Invoke();
                    break;
                case PInvoke.WM_CONTEXTMENU:
                    ShowMenu((short)(wParam.Value & 0xFFFF), (short)((wParam.Value >> 16) & 0xFFFF));
                    break;
            }

            return default;
        }

        if (message == _taskbarCreated)
        {
            IsShown = false;
            Vanished?.Invoke();
            return default;
        }

        return PInvoke.DefWindowProc(window, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        if (_isMenuOpen)
            return;

        _isMenuOpen = true;
        var menu = PInvoke.CreatePopupMenu();
        try
        {
            fixed (char* open = _texts.Open)
            fixed (char* exit = _texts.Exit)
            {
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, OpenCommand, open);
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
                PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, ExitCommand, exit);
            }

            PInvoke.SetMenuDefaultItem(menu, (uint)OpenCommand, 0);

            // Без этого меню не закрылось бы от щелчка мимо, а второе сообщение нужно, чтобы оно открылось и в следующий раз
            PInvoke.SetForegroundWindow(_window);
            var side = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_MENUDROPALIGNMENT) != 0
                ? TRACK_POPUP_MENU_FLAGS.TPM_RIGHTALIGN
                : TRACK_POPUP_MENU_FLAGS.TPM_LEFTALIGN;
            var chosen = PInvoke.TrackPopupMenuEx(
                menu,
                (uint)(side | TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON
                    | TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY),
                x,
                y,
                _window,
                null);
            PInvoke.PostMessage(_window, PInvoke.WM_NULL, 0, 0);

            if ((nuint)chosen.Value == OpenCommand)
                OpenRequested?.Invoke();
            else if ((nuint)chosen.Value == ExitCommand)
                ExitRequested?.Invoke();
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
            _isMenuOpen = false;
        }
    }
}
