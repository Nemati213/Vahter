using System.ComponentModel;
using System.Runtime.InteropServices;
using Vahter.Core.Memory;
using Windows.Win32;
using Windows.Win32.System.ProcessStatus;

namespace Vahter.Native;

/// <summary>Память машины. GlobalMemoryStatusEx не годится: его предел выделения урезан пределом нашего процесса.</summary>
public sealed class SystemMemoryStatusSource : IMemoryStatusSource
{
    public unsafe MemoryStatus Read()
    {
        PERFORMANCE_INFORMATION info = default;
        if (!PInvoke.K32GetPerformanceInfo(&info, (uint)sizeof(PERFORMANCE_INFORMATION)))
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        var page = (long)info.PageSize;
        return new MemoryStatus(
            TotalPhysical: (long)info.PhysicalTotal * page,
            AvailablePhysical: (long)info.PhysicalAvailable * page,
            CommitTotal: (long)info.CommitTotal * page,
            CommitLimit: (long)info.CommitLimit * page);
    }
}
