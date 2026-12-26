using Windows.Win32;

namespace Vahter.Native;

/// <summary>Время с загрузки Windows. Идёт и во сне, а перевода часов не замечает.</summary>
public static class InterruptClock
{
    public static TimeSpan Now
    {
        get
        {
            // Единицы те же, что у TimeSpan: 100 нс
            PInvoke.QueryInterruptTime(out var ticks);
            return new TimeSpan((long)ticks);
        }
    }
}
