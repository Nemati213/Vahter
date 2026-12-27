using System.Runtime.InteropServices;
using Vahter.Core.Desktop;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace Vahter.Native.Desktop;

/// <summary>Кто сейчас играет или записывает звук. Сам звук не слушает: Windows и так знает, у кого он идёт.</summary>
public sealed class SoundActivity : ISoundActivity
{
    public IReadOnlySet<int>? GetProcessIds()
    {
        try
        {
            return Read();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            // Служба звука выключена или наушники отключили посреди вопроса
            return null;
        }
    }

    private static unsafe HashSet<int> Read()
    {
        var found = new HashSet<int>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        enumerator.EnumAudioEndpoints(EDataFlow.eAll, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var devices);
        devices.GetCount(out var deviceCount);
        for (uint i = 0; i < deviceCount; i++)
        {
            devices.Item(i, out var device);
            var id = typeof(IAudioSessionManager2).GUID;
            device.Activate(&id, CLSCTX.CLSCTX_ALL, null, out var activated);
            var sessions = ((IAudioSessionManager2)activated).GetSessionEnumerator();
            sessions.GetCount(out var sessionCount);
            for (var j = 0; j < sessionCount; j++)
            {
                sessions.GetSession(j, out var session);
                AudioSessionState state;
                session.GetState(&state);
                if (state != AudioSessionState.AudioSessionStateActive)
                    continue;

                // Сеанс бывает общим для нескольких процессов, тогда PID здесь тот, кто его начал
                ((IAudioSessionControl2)session).GetProcessId(out var pid);
                found.Add((int)pid);
            }
        }

        return found;
    }
}
