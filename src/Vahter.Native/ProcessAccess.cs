using Microsoft.Win32.SafeHandles;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Windows.Win32.System.Threading;

namespace Vahter.Native;

public sealed class ProcessAccess : IProcessAccess
{
    public IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights)
    {
        var access = ToAccess(rights);
        var status = OpenStatus.Denied;
        SafeProcessHandle? handle = null;

        // Право ждать выхода нужно после закрытия. Не дали: закрыть можно и без него
        if (rights.HasFlag(ProcessRights.Terminate))
            status = ProcessHandles.Open(key, access | PROCESS_ACCESS_RIGHTS.PROCESS_SYNCHRONIZE, out handle);
        if (status == OpenStatus.Denied)
            status = ProcessHandles.Open(key, access, out handle);

        return status switch
        {
            OpenStatus.Verified => new VerifiedProcess(key, handle),
            OpenStatus.Denied => new VerifiedProcess(key, handle: null),
            _ => null,
        };
    }

    private static PROCESS_ACCESS_RIGHTS ToAccess(ProcessRights rights)
    {
        PROCESS_ACCESS_RIGHTS access = 0;
        if (rights.HasFlag(ProcessRights.Terminate))
            access |= PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE;
        if (rights.HasFlag(ProcessRights.SuspendResume))
            access |= PROCESS_ACCESS_RIGHTS.PROCESS_SUSPEND_RESUME;
        if (rights.HasFlag(ProcessRights.SetInformation))
            access |= PROCESS_ACCESS_RIGHTS.PROCESS_SET_INFORMATION;
        return access;
    }
}
