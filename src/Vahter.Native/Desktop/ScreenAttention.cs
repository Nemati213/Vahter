using Vahter.Core.Desktop;
using Vahter.Native.Focus;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;

namespace Vahter.Native.Desktop;

/// <summary>Увидит ли кто-нибудь окно на экране. Не удалось узнать хоть что-то: считаем, что не увидит.</summary>
public sealed unsafe class ScreenAttention : IScreenAttention
{
    /// <summary>Мышь и клавиатуру не трогали дольше: человек, скорее всего, отошёл.</summary>
    internal static readonly TimeSpan MaxIdle = TimeSpan.FromMinutes(5);

    public bool CanSeeWarning() =>
        IsScreenVisible()
        && !ForegroundReader.IsSecureDesktop()
        && PInvoke.SHQueryUserNotificationState(out var state).Succeeded
        && IsVisibleIn(state)
        && GetIdleTime() <= MaxIdle;

    public bool IsScreenVisible() => !DisplayState.IsOff && !ForegroundReader.IsSessionLocked();

    /// <summary>
    /// Поверх игры на весь экран и показа слайдов окно не видно или ему там не место. Обычное приложение на весь экран
    /// (<c>QUNS_BUSY</c>) не мешает: наше окно выше всех.
    /// </summary>
    internal static bool IsVisibleIn(QUERY_USER_NOTIFICATION_STATE state) => state is
        QUERY_USER_NOTIFICATION_STATE.QUNS_ACCEPTS_NOTIFICATIONS
        or QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
        or QUERY_USER_NOTIFICATION_STATE.QUNS_QUIET_TIME
        or QUERY_USER_NOTIFICATION_STATE.QUNS_APP;

    /// <summary>Сколько прошло от одного показания часов Windows до другого. Каждые 49 дней они начинаются с нуля.</summary>
    internal static TimeSpan Between(uint input, uint now)
    {
        var passed = unchecked((int)(now - input));

        // Нажали уже после того, как мы посмотрели на часы
        return TimeSpan.FromMilliseconds(Math.Max(0, passed));
    }

    private static TimeSpan GetIdleTime()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)sizeof(LASTINPUTINFO) };
        return PInvoke.GetLastInputInfo(ref info) ? Between(info.dwTime, (uint)Environment.TickCount) : TimeSpan.MaxValue;
    }
}
