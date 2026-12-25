using Windows.Win32;

namespace Vahter.Native;

public static class ProcessorInfo
{
    private const ushort AllProcessorGroups = 0xFFFF;

    /// <summary>
    /// Логические процессоры всей машины. Environment.ProcessorCount не годится: он учитывает только ядра,
    /// разрешённые нашему процессу.
    /// </summary>
    public static int LogicalProcessorCount { get; } = Read();

    private static int Read() =>
        PInvoke.GetActiveProcessorCount(AllProcessorGroups) is var count and > 0
            ? (int)count
            : Environment.ProcessorCount;
}
