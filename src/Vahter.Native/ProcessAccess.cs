using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Windows.Win32.System.Threading;

namespace Vahter.Native;

public sealed class ProcessAccess : IProcessAccess
{
    public IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights) =>
        ProcessHandles.Open(key, ToAccess(rights), out var handle) switch
        {
            OpenStatus.Verified => new VerifiedProcess(key, handle),
            OpenStatus.Denied => new VerifiedProcess(key, handle: null),
            _ => null,
        };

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
