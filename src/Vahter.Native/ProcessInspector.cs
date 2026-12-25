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
        // Имя при запуске. Из пути его брать нельзя: обновление Windows переименовывает файл работающего процесса,
        // и explorer.exe стал бы обычной программой. PID не сменится, пока открыт дескриптор
        ImagePaths.TryQueryByPid(key.Pid, out var nativeName);
        var path = ImagePaths.FromHandle(handle) ?? ImagePaths.ToDosPath(nativeName);

        return new ProcessFacts
        {
            Key = key,
            ImageName = GetName(key, nativeName),
            ImagePath = ImagePaths.ToLongPath(path),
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
                ImagePath = ImagePaths.ToLongPath(ImagePaths.ToDosPath(nativeName)),
            }
            : null;

    /// <summary>Пустая строка, если имя узнать не удалось: политика на такое отвечает отказом.</summary>
    private static string GetName(ProcessKey key, string? nativeName) =>
        key.Pid == SystemPid
            ? "System"
            : Path.GetFileName(ImagePaths.ToLongPath(ImagePaths.ToDosPath(nativeName)) ?? nativeName) ?? string.Empty;

    private static unsafe bool? ReadProtection(SafeProcessHandle handle)
    {
        byte protection;
        var status = Nt.NtQueryInformationProcess(
            handle, Nt.ProcessProtectionInformationClass, &protection, sizeof(byte), null);
        return status >= 0 ? (protection & ProtectionTypeMask) != 0 : null;
    }
}
