namespace Vahter.Core.Protection;

/// <summary>Чем занят системный процесс. От этого зависит, что с ним можно делать.</summary>
internal enum SystemRole
{
    Kernel,
    Critical,
    Session,
    ServiceHost,
    Defender,
    Updater,
    VirtualMachine,
    Explorer,
    Shell,
    Audio,
}

/// <param name="Role">Чем занят.</param>
/// <param name="Home">Где лежит настоящий файл. None: файла у настоящего процесса нет.</param>
internal sealed record SystemProcess(SystemRole Role, SystemLocation Home);

/// <summary>Системные имена и места, где лежат настоящие файлы. Имя в другом месте похоже на подделку.</summary>
internal static class SystemProcesses
{
    private const SystemLocation Folder = SystemLocation.System | SystemLocation.ComponentStore;

    private static readonly Dictionary<string, SystemProcess> ByName = Build();

    public static SystemProcess? Find(string imageName) => ByName.GetValueOrDefault(imageName);

    private static Dictionary<string, SystemProcess> Build()
    {
        var all = new Dictionary<string, SystemProcess>(StringComparer.OrdinalIgnoreCase);

        Add(SystemRole.Kernel, SystemLocation.None,
            "System", "System Idle Process", "Registry", "Memory Compression", "MemCompression", "Secure System");
        Add(SystemRole.VirtualMachine, SystemLocation.None, "vmmem", "vmmemWSL");
        Add(SystemRole.VirtualMachine, Folder, "vmwp.exe");
        Add(SystemRole.Critical, Folder, "smss.exe", "csrss.exe", "wininit.exe", "services.exe");
        Add(SystemRole.Session, Folder,
            "winlogon.exe", "LogonUI.exe", "userinit.exe", "lsass.exe", "LsaIso.exe", "NgcIso.exe", "BioIso.exe",
            "dwm.exe", "fontdrvhost.exe");
        Add(SystemRole.ServiceHost, Folder, "svchost.exe");
        Add(SystemRole.Defender, Folder | SystemLocation.Defender,
            "smartscreen.exe", "SecurityHealthService.exe", "SecurityHealthSystray.exe", "SecurityHealthHost.exe");
        Add(SystemRole.Defender, SystemLocation.Defender,
            "MsMpEng.exe", "NisSrv.exe", "MpCmdRun.exe", "MpDefenderCoreService.exe", "MsSense.exe");
        Add(SystemRole.Defender, SystemLocation.SystemApps | SystemLocation.ComponentStore, "CHXSmartScreen.exe");
        Add(SystemRole.Updater, SystemLocation.Servicing | SystemLocation.ComponentStore, "TrustedInstaller.exe", "TiWorker.exe");
        Add(SystemRole.Explorer, SystemLocation.Windows | Folder, "explorer.exe");
        Add(SystemRole.Shell, Folder,
            "sihost.exe", "ctfmon.exe", "ShellHost.exe", "ApplicationFrameHost.exe", "RuntimeBroker.exe", "dllhost.exe",
            "taskhostw.exe", "conhost.exe", "ShellHost_UIA.exe",
            // Экран блокировки, запрос пароля и прав администратора: замороженные не пустят обратно к рабочему столу
            "LockAppHost.exe", "LockScreenContentServer.exe", "CredentialUIBroker.exe", "consent.exe");
        Add(SystemRole.Shell, SystemLocation.SystemApps | SystemLocation.ComponentStore,
            "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "SearchHost.exe", "TextInputHost.exe",
            "Microsoft.AsyncTextService.exe", "LockApp.exe", "CredDialogHost.exe", "LogonWebHostProduct.exe");
        Add(SystemRole.Audio, Folder, "audiodg.exe");

        return all;

        void Add(SystemRole role, SystemLocation home, params string[] names)
        {
            var process = new SystemProcess(role, home);
            foreach (var name in names)
                all.Add(name, process);
        }
    }
}
