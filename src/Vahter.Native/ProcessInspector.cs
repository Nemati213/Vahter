using Microsoft.Win32.SafeHandles;
using Vahter.Core.Processes;
using Windows.Win32;

namespace Vahter.Native;

public sealed class ProcessInspector : IProcessInspector
{
    private const int SystemPid = 4;
    private const int ProtectionTypeMask = 0b111;

    public ProcessFacts? Inspect(ProcessKey key)
    {
        var status = ProcessHandles.Open(key, 0, out var handle);
        using (handle)
        {
            return status switch
            {
                OpenStatus.Verified => ReadAll(key, handle!),
                OpenStatus.Denied => ReadNameOnly(key),
                _ => null,
            };
        }
    }

    private static ProcessFacts ReadAll(ProcessKey key, SafeProcessHandle handle)
    {
        // У процессов без файла (Registry) пути нет, но имя есть. PID не сменится, пока открыт дескриптор
        string? nativeName = null;
        var path = ImagePaths.FromHandle(handle);
        if (path is null)
            ImagePaths.TryQueryByPid(key.Pid, out nativeName);

        return new ProcessFacts
        {
            Key = key,
            ImageName = GetName(key, path ?? nativeName),
            ImagePath = path ?? ImagePaths.ToDosPath(nativeName),
            IsCritical = PInvoke.IsProcessCritical(handle, out var critical) ? (bool)critical : null,
            IsProtected = ReadProtection(handle),
            SessionId = PInvoke.ProcessIdToSessionId((uint)key.Pid, out var session) ? (int)session : null,
        };
    }

    // Время создания сверить нечем, под этим PID может быть уже другой. Поэтому остальное остаётся неизвестным
    private static ProcessFacts? ReadNameOnly(ProcessKey key) =>
        ImagePaths.TryQueryByPid(key.Pid, out var nativeName)
            ? new ProcessFacts
            {
                Key = key,
                ImageName = GetName(key, nativeName),
                ImagePath = ImagePaths.ToDosPath(nativeName),
            }
            : null;

    private static string GetName(ProcessKey key, string? path) =>
        key.Pid == SystemPid ? "System" : Path.GetFileName(path) ?? string.Empty;

    private static unsafe bool? ReadProtection(SafeProcessHandle handle)
    {
        byte protection;
        var status = Nt.NtQueryInformationProcess(
            handle, Nt.ProcessProtectionInformationClass, &protection, sizeof(byte), null);
        return status >= 0 ? (protection & ProtectionTypeMask) != 0 : null;
    }
}
