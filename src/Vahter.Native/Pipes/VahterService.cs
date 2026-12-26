using System.IO.Pipes;
using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.Security.Authorization;
using Windows.Win32.System.Services;

namespace Vahter.Native.Pipes;

/// <summary>Отличает службу Vahter от программы, которая заняла имя канала раньше неё.</summary>
public static class VahterService
{
    /// <summary>Под этим именем службу надо установить.</summary>
    public const string Name = "Vahter";

    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);

    /// <remarks>Главное здесь владелец: назначить им SYSTEM без прав администратора нельзя. PID отсекает другие службы.</remarks>
    internal static bool Owns(NamedPipeClientStream pipe) =>
        IsOwnedBy(pipe, LocalSystem)
        && PInvoke.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)
        && pid != 0
        && pid == FindProcessId(Name);

    internal static unsafe bool IsOwnedBy(PipeStream pipe, SecurityIdentifier expected)
    {
        PSID owner;
        PSECURITY_DESCRIPTOR descriptor;
        var error = PInvoke.GetSecurityInfo(
            (HANDLE)pipe.SafePipeHandle.DangerousGetHandle(),
            SE_OBJECT_TYPE.SE_KERNEL_OBJECT,
            OBJECT_SECURITY_INFORMATION.OWNER_SECURITY_INFORMATION,
            &owner,
            null,
            null,
            null,
            &descriptor);
        if (error != WIN32_ERROR.ERROR_SUCCESS)
            return false;

        try
        {
            return !owner.IsNull && new SecurityIdentifier((nint)owner.Value) == expected;
        }
        finally
        {
            PInvoke.LocalFree((HLOCAL)descriptor.Value);
        }
    }

    /// <summary>0, если такой службы нет или она не запущена.</summary>
    internal static unsafe uint FindProcessId(string service)
    {
        using var manager = PInvoke.OpenSCManager(null, null, PInvoke.SC_MANAGER_CONNECT);
        if (manager.IsInvalid)
            return 0;

        using var handle = PInvoke.OpenService(manager, service, PInvoke.SERVICE_QUERY_STATUS);
        SERVICE_STATUS_PROCESS status;
        return !handle.IsInvalid
            && PInvoke.QueryServiceStatusEx(
                handle, SC_STATUS_TYPE.SC_STATUS_PROCESS_INFO, new Span<byte>(&status, sizeof(SERVICE_STATUS_PROCESS)), out _)
            ? status.dwProcessId
            : 0;
    }
}
