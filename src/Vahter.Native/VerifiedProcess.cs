using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Vahter.Native;

/// <param name="key">Кто открыт.</param>
/// <param name="handle">null, если Windows не дала прав: тогда любое действие отвечает «нет прав».</param>
internal sealed class VerifiedProcess(ProcessKey key, SafeProcessHandle? handle) : IVerifiedProcess
{
    // Код завершения, который ставит и «Диспетчер задач»
    private const int KilledExitCode = 1;

    public ProcessKey Key => key;

    public ActionResult Terminate() => Act(h => FromStatus(h, Nt.NtTerminateProcess(h, KilledExitCode)));

    public bool WaitForExit(TimeSpan timeout)
    {
        if (handle is null)
            return false;

        switch (PInvoke.WaitForSingleObject(handle, (uint)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue)))
        {
            case WAIT_EVENT.WAIT_OBJECT_0:
                return true;
            case WAIT_EVENT.WAIT_TIMEOUT:
                return false;
            default:
                // Права ждать Windows не дала: остаётся спрашивать
                return SpinWait.SpinUntil(() => ProcessHandles.HasExited(handle), timeout);
        }
    }

    public ActionResult Suspend() => Act(h => FromStatus(h, Nt.NtSuspendProcess(h)));

    public ActionResult Resume() => Act(h => FromStatus(h, Nt.NtResumeProcess(h)));

    public ActionResult SetPriority(ProcessPriority priority)
    {
        PROCESS_CREATION_FLAGS? priorityClass = priority switch
        {
            ProcessPriority.Idle => PROCESS_CREATION_FLAGS.IDLE_PRIORITY_CLASS,
            ProcessPriority.BelowNormal => PROCESS_CREATION_FLAGS.BELOW_NORMAL_PRIORITY_CLASS,
            ProcessPriority.Normal => PROCESS_CREATION_FLAGS.NORMAL_PRIORITY_CLASS,
            ProcessPriority.AboveNormal => PROCESS_CREATION_FLAGS.ABOVE_NORMAL_PRIORITY_CLASS,
            ProcessPriority.High => PROCESS_CREATION_FLAGS.HIGH_PRIORITY_CLASS,
            _ => null,
        };

        return Act(h => priorityClass is { } value
            ? FromWin32(h, PInvoke.SetPriorityClass(h, value))
            : ActionResult.Failed((int)WIN32_ERROR.ERROR_INVALID_PARAMETER));
    }

    public ActionResult SetAffinity(ulong mask) => Act(h =>
    {
        if (!PInvoke.GetProcessAffinityMask(h, out _, out var system))
            return FromWin32(h, false);

        if (mask == 0 || (mask & ~(ulong)system) != 0)
            return ActionResult.Failed((int)WIN32_ERROR.ERROR_INVALID_PARAMETER);

        return FromWin32(h, PInvoke.SetProcessAffinityMask(h, (nuint)mask));
    });

    public ActionResult SetSpeed(SpeedMode mode) => Act(h =>
    {
        if (!Enum.IsDefined(mode))
            return ActionResult.Failed((int)WIN32_ERROR.ERROR_INVALID_PARAMETER);

        // Первая маска говорит, что решает не Windows, вторая, что именно решено
        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PInvoke.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = mode == SpeedMode.Auto ? 0 : PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = mode == SpeedMode.Eco ? PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
        };
        return FromWin32(h, PInvoke.SetProcessInformation(
            h, PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, MemoryMarshal.AsBytes(new ReadOnlySpan<PROCESS_POWER_THROTTLING_STATE>(in state))));
    });

    public SpeedMode? GetSpeed()
    {
        if (handle is null || ProcessHandles.HasExited(handle))
            return null;

        var state = new PROCESS_POWER_THROTTLING_STATE { Version = PInvoke.PROCESS_POWER_THROTTLING_CURRENT_VERSION };
        if (!PInvoke.GetProcessInformation(
            handle, PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, MemoryMarshal.AsBytes(new Span<PROCESS_POWER_THROTTLING_STATE>(ref state))))
        {
            return null;
        }

        return (state.ControlMask & PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) == 0 ? SpeedMode.Auto
            : (state.StateMask & PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) == 0 ? SpeedMode.Full
            : SpeedMode.Eco;
    }

    public ProcessPriority? GetPriority()
    {
        if (handle is null || ProcessHandles.HasExited(handle))
            return null;

        return (PROCESS_CREATION_FLAGS)PInvoke.GetPriorityClass(handle) switch
        {
            PROCESS_CREATION_FLAGS.IDLE_PRIORITY_CLASS => ProcessPriority.Idle,
            PROCESS_CREATION_FLAGS.BELOW_NORMAL_PRIORITY_CLASS => ProcessPriority.BelowNormal,
            PROCESS_CREATION_FLAGS.NORMAL_PRIORITY_CLASS => ProcessPriority.Normal,
            PROCESS_CREATION_FLAGS.ABOVE_NORMAL_PRIORITY_CLASS => ProcessPriority.AboveNormal,
            PROCESS_CREATION_FLAGS.HIGH_PRIORITY_CLASS => ProcessPriority.High,
            _ => null,
        };
    }

    public AffinityInfo? GetAffinity()
    {
        if (handle is null || ProcessHandles.HasExited(handle))
            return null;

        // Обе маски нулевые, если потоки процесса живут в нескольких группах процессоров
        return PInvoke.GetProcessAffinityMask(handle, out var process, out var system) && system != 0
            ? new AffinityInfo(process, system)
            : null;
    }

    public void Dispose() => handle?.Dispose();

    private ActionResult Act(Func<SafeProcessHandle, ActionResult> action)
    {
        if (handle is null)
            return ActionResult.AccessDenied;

        // Дескриптор держит завершившийся процесс в системе, и часть вызовов над ним «удаётся»
        return ProcessHandles.HasExited(handle) ? ActionResult.AlreadyExited : action(handle);
    }

    private static ActionResult FromStatus(SafeProcessHandle handle, int status) => status switch
    {
        >= 0 => ActionResult.Done,
        Nt.StatusProcessIsTerminating => ActionResult.AlreadyExited,
        _ when ProcessHandles.HasExited(handle) => ActionResult.AlreadyExited,
        Nt.StatusAccessDenied => ActionResult.AccessDenied,
        _ => ActionResult.Failed(Nt.RtlNtStatusToDosError(status)),
    };

    private static ActionResult FromWin32(SafeProcessHandle handle, bool succeeded)
    {
        if (succeeded)
            return ActionResult.Done;

        var error = Marshal.GetLastPInvokeError();
        if (ProcessHandles.HasExited(handle))
            return ActionResult.AlreadyExited;

        return error == (int)WIN32_ERROR.ERROR_ACCESS_DENIED ? ActionResult.AccessDenied : ActionResult.Failed(error);
    }
}
