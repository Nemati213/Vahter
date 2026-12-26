using System.Security.AccessControl;
using System.Security.Principal;

namespace Vahter.Service;

/// <summary>
/// Папка службы. Создать папку в ProgramData заранее может любой пользователь, и тогда служба писала бы в чужую папку
/// с правами системы. Поэтому своей считается только та, куда никто, кроме администраторов, писать не может.
/// </summary>
internal static class DataFolder
{
    private const FileSystemRights Writing =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes
        | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership

        // GENERIC_WRITE и GENERIC_ALL: в правах, которые достанутся вложенным файлам, Windows хранит их в таком виде
        | (FileSystemRights)0x50000000;

    /// <exception cref="UnauthorizedAccessException">Папка уже есть, и писать в неё может кто-то ещё.</exception>
    public static void Prepare(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists)
        {
            // Права сразу при создании: между двумя шагами в папку успели бы что-то положить
            folder.Create(CreateSecurity());
        }

        // Проверяется и только что созданная: её могли создать раньше нас
        folder.Refresh();
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || !IsOurs(folder.GetAccessControl()))
        {
            throw new UnauthorizedAccessException(
                $"Папке {path} нельзя доверять: в неё может писать кто-то ещё. Удалите её, служба создаст новую");
        }
    }

    private static HashSet<SecurityIdentifier> Trusted()
    {
        using var self = WindowsIdentity.GetCurrent();
        return
        [
            self.User!,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        ];
    }

    private static DirectorySecurity CreateSecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in Trusted())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }

        return security;
    }

    private static bool IsOurs(DirectorySecurity security)
    {
        var trusted = Trusted();
        return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
            && trusted.Contains(owner)
            && security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .All(x => x.AccessControlType == AccessControlType.Deny
                    || (x.FileSystemRights & Writing) == 0
                    || trusted.Contains((SecurityIdentifier)x.IdentityReference));
    }
}
