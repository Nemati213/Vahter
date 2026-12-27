using System.Runtime.InteropServices;
using Vahter.Core.Processes;
using Vahter.Core.Usage;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.RemoteDesktop;
using Windows.Win32.System.StationsAndDesktops;

namespace Vahter.Native.Focus;

/// <summary>Чьё окно сейчас активно. Заголовок окна не читает. Вызывать из одного потока.</summary>
internal sealed unsafe class ForegroundReader
{
    private const string FrameClass = "ApplicationFrameWindow";
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";

    // Окна проводника, которые не папки: рабочий стол, панель задач, значки у часов, переключение по Alt+Tab
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame",
    };

    // Меню «Пуск», поиск, центр уведомлений, экран блокировки
    private static readonly string SystemApps =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemApps") + '\\';

    private (HWND Window, int Pid, FocusSample Sample) _last;

    public FocusSample Read()
    {
        if (DisplayState.IsOff || IsSessionLocked() || IsSecureDesktop())
            return FocusSample.Nobody;

        var window = PInvoke.GetForegroundWindow();
        return window.IsNull ? FocusSample.Nobody : Read(window);
    }

    internal FocusSample Read(HWND window)
    {
        var className = GetClass(window);
        var pid = GetPid(window);
        if (pid == 0)
            return FocusSample.Unknown;

        if (ShellClasses.Contains(className) && pid == GetPid(PInvoke.GetShellWindow()))
            return FocusSample.Nobody;

        if (className == FrameClass)
        {
            // Рамка чужая, сама программа внутри. Не нашлась: рамке это время не приписываем
            pid = FindHosted(window, pid);
            if (pid == 0)
                return FocusSample.Unknown;
        }

        // Пока окно живо, жив и его процесс, поэтому второй раз узнавать незачем
        if (_last.Window == window && _last.Pid == pid)
            return _last.Sample;

        var sample = Identify(pid);
        if (sample.State != FocusState.Unknown)
            _last = (window, pid, sample);
        return sample;
    }

    private static FocusSample Identify(int pid)
    {
        if (FindKey(pid) is not { } key)
            return FocusSample.Unknown;

        return ImagePaths.AtStart(key)?.StartsWith(SystemApps, StringComparison.OrdinalIgnoreCase) == true
            ? FocusSample.Nobody
            : FocusSample.Of(key);
    }

    private static ProcessKey? FindKey(int pid)
    {
        if (ProcessHandles.TryGetKey(pid) is { } key)
            return key;

        // Процесс не дали открыть, а в снимке время создания есть у всех
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        return snapshots.Capture().Processes.FirstOrDefault(x => x.Key.Pid == pid)?.Key;
    }

    private static int FindHosted(HWND frame, int framePid)
    {
        fixed (char* name = CoreWindowClass)
        {
            for (var child = PInvoke.FindWindowEx(frame, default, name, null); !child.IsNull; child = PInvoke.FindWindowEx(frame, child, name, null))
            {
                if (GetPid(child) is var pid && pid != 0 && pid != framePid)
                    return pid;
            }
        }

        return 0;
    }

    private static string GetClass(HWND window)
    {
        // Длиннее имён классов не бывает
        Span<char> name = stackalloc char[257];
        return new string(name[..PInvoke.GetClassName(window, name)]);
    }

    private static int GetPid(HWND window)
    {
        uint pid = 0;
        return PInvoke.GetWindowThreadProcessId(window, &pid) == 0 ? 0 : (int)pid;
    }

    /// <summary>Сеанс заблокирован, или к компьютеру подключён другой пользователь.</summary>
    internal static bool IsSessionLocked()
    {
        PWSTR buffer;
        uint size;
        if (!PInvoke.WTSQuerySessionInformation(default, PInvoke.WTS_CURRENT_SESSION, WTS_INFO_CLASS.WTSSessionInfoEx, &buffer, &size))
            return false;

        try
        {
            var info = (WTSINFOEXW*)buffer.Value;
            return size >= sizeof(WTSINFOEXW)
                && info->Level == 1
                && (info->Data.WTSInfoExLevel1.SessionState != WTS_CONNECTSTATE_CLASS.WTSActive
                    || info->Data.WTSInfoExLevel1.SessionFlags == PInvoke.WTS_SESSIONSTATE_LOCK);
        }
        finally
        {
            PInvoke.WTSFreeMemory(buffer.Value);
        }
    }

    /// <summary>Запрос прав администратора идёт на отдельном рабочем столе, и открыть его Windows не даёт.</summary>
    internal static bool IsSecureDesktop()
    {
        var desktop = PInvoke.OpenInputDesktop(0, false, DESKTOP_ACCESS_FLAGS.DESKTOP_READOBJECTS);
        if (desktop.IsNull)
            return Marshal.GetLastPInvokeError() == (int)WIN32_ERROR.ERROR_ACCESS_DENIED;

        PInvoke.CloseDesktop(desktop);
        return false;
    }
}
