using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Processes;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Vahter.Native;

internal enum OpenStatus
{
    /// <summary>Открыт, это именно тот процесс, и он жив.</summary>
    Verified,

    /// <summary>Процесса нет, он завершился, или его PID достался другому.</summary>
    Gone,

    /// <summary>PID занят, но узнать, тот ли это процесс, или получить нужное право нельзя.</summary>
    Denied,
}

/// <summary>Единственное место, где открываются процессы: без сверки времени создания дескриптор наружу не выходит.</summary>
internal static class ProcessHandles
{
    private const int StillActive = 259;

    /// <param name="key">Кого открыть.</param>
    /// <param name="access">Права сверх чтения основных сведений.</param>
    /// <param name="handle">Не null только при <see cref="OpenStatus.Verified"/>. Закрывает вызывающий.</param>
    public static OpenStatus Open(ProcessKey key, PROCESS_ACCESS_RIGHTS access, out SafeProcessHandle? handle)
    {
        const PROCESS_ACCESS_RIGHTS Limited = PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION;

        var status = OpenOnce(key, access | Limited, out handle);
        if (status != OpenStatus.Denied || (access & ~Limited) == 0)
            return status;

        // Лишнее право могли не дать чужому процессу с тем же PID. Тогда честный ответ «уже завершился»
        var identity = OpenOnce(key, Limited, out var limited);
        limited?.Dispose();
        return identity == OpenStatus.Gone ? OpenStatus.Gone : OpenStatus.Denied;
    }

    /// <summary>Личность того, кто сейчас живёт под этим PID. null, если его нет, он завершился или открыть его не дали.</summary>
    public static ProcessKey? TryGetKey(int pid)
    {
        using var handle = new SafeProcessHandle(
            (nint)PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid), ownsHandle: true);
        return !handle.IsInvalid && TryReadTimes(handle, out var created, out var exited) && !IsExited(handle, exited)
            ? new ProcessKey(pid, created)
            : null;
    }

    public static bool HasExited(SafeProcessHandle handle) =>
        !TryReadTimes(handle, out _, out var exited) || IsExited(handle, exited);

    public static bool TryReadTimes(SafeProcessHandle handle, out long created, out long exited)
    {
        var ok = PInvoke.GetProcessTimes(handle, out var createTime, out var exitTime, out _, out _);
        created = ok ? ToInt64(createTime) : 0;
        exited = ok ? ToInt64(exitTime) : 0;
        return ok;
    }

    private static OpenStatus OpenOnce(ProcessKey key, PROCESS_ACCESS_RIGHTS access, out SafeProcessHandle? handle)
    {
        handle = null;
        if (key.Pid <= 0)
            return OpenStatus.Gone;

        var opened = new SafeProcessHandle((nint)PInvoke.OpenProcess(access, false, (uint)key.Pid), ownsHandle: true);
        if (opened.IsInvalid)
        {
            var error = (WIN32_ERROR)Marshal.GetLastPInvokeError();
            opened.Dispose();
            return error == WIN32_ERROR.ERROR_INVALID_PARAMETER ? OpenStatus.Gone : OpenStatus.Denied;
        }

        var status = Verify(key, opened);
        if (status == OpenStatus.Verified)
            handle = opened;
        else
            opened.Dispose();
        return status;
    }

    private static OpenStatus Verify(ProcessKey key, SafeProcessHandle handle)
    {
        if (!TryReadTimes(handle, out var created, out var exited))
            return OpenStatus.Denied;

        // OpenProcess не смотрит на два младших бита PID и по чужому номеру откроет соседа
        if (created != key.CreateTime || PInvoke.GetProcessId(handle) != (uint)key.Pid)
            return OpenStatus.Gone;

        return IsExited(handle, exited) ? OpenStatus.Gone : OpenStatus.Verified;
    }

    // Процесс мог сам выйти с кодом 259, поэтому одного кода мало. У живого время завершения нулевое
    private static bool IsExited(SafeProcessHandle handle, long exited) =>
        exited != 0 || (PInvoke.GetExitCodeProcess(handle, out var code) && code != StillActive);

    private static long ToInt64(FILETIME time) => ((long)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;
}
