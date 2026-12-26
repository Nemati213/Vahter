using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Vahter.Native.Focus;

/// <summary>Горит ли экран. Экран на весь компьютер один, поэтому подписка тоже одна, до конца процесса.</summary>
internal static unsafe class DisplayState
{
    private const int Unknown = -1;
    private const int Off = 0;

    private static readonly bool IsSubscribed = Subscribe();

    private static int s_state = Unknown;

    /// <summary>false и тогда, когда узнать не удалось: лучше посчитать лишнее, чем потерять целый день.</summary>
    public static bool IsOff => IsSubscribed && Volatile.Read(ref s_state) == Off;

    /// <summary>Windows уже сообщила, горит ли экран. Делает она это сразу после подписки.</summary>
    internal static bool IsKnown => IsSubscribed && Volatile.Read(ref s_state) != Unknown;

    private static bool Subscribe()
    {
        // Память не освобождаем: подписка живёт столько же, сколько процесс
        var recipient = (Recipient*)NativeMemory.Alloc((nuint)sizeof(Recipient));
        *recipient = new Recipient { Callback = &OnChanged };

        var setting = PInvoke.GUID_CONSOLE_DISPLAY_STATE;
        void* registration;
        return PInvoke.PowerSettingRegisterNotification(
            &setting, REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_CALLBACK, (HANDLE)(nint)recipient, &registration) == WIN32_ERROR.ERROR_SUCCESS;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnChanged(void* context, uint type, void* setting)
    {
        if (type == PInvoke.PBT_POWERSETTINGCHANGE && setting is not null)
            Volatile.Write(ref s_state, *(int*)((byte*)setting + Marshal.OffsetOf<POWERBROADCAST_SETTING>(nameof(POWERBROADCAST_SETTING.Data))));
        return 0;
    }

    /// <summary>DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS. В CsWin32 вместо указателя стоит делегат, а его Windows не поймёт.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Recipient
    {
        public delegate* unmanaged[Stdcall]<void*, uint, void*, uint> Callback;
        public void* Context;
    }
}
