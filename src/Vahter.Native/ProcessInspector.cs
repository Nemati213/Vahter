using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Processes;
using Windows.Win32;
using Windows.Win32.Security;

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
            IsOwnedByUser = ReadOwner(handle) is { } owner ? IsAccount(owner) : null,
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

    /// <summary>Люди и администраторы. SYSTEM, служебные записи и учётные записи окон Windows сюда не входят.</summary>
    internal static bool IsAccount(SecurityIdentifier owner) =>
        owner.IsAccountSid() || owner.Value.StartsWith("S-1-12-1-", StringComparison.Ordinal);

    private static unsafe SecurityIdentifier? ReadOwner(SafeProcessHandle handle)
    {
        if (!PInvoke.OpenProcessToken(handle, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
            return null;

        using (token)
        {
            // Сам SID ложится в этот же буфер, структура только указывает на него
            var size = (uint)(sizeof(TOKEN_USER) + SecurityIdentifier.MaxBinaryLength);
            var user = stackalloc byte[(int)size];
            return PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenUser, user, size, out _)
                ? new SecurityIdentifier((nint)((TOKEN_USER*)user)->User.Sid.Value)
                : null;
        }
    }

    private static unsafe bool? ReadProtection(SafeProcessHandle handle)
    {
        byte protection;
        var status = Nt.NtQueryInformationProcess(
            handle, Nt.ProcessProtectionInformationClass, &protection, sizeof(byte), null);
        return status >= 0 ? (protection & ProtectionTypeMask) != 0 : null;
    }
}
