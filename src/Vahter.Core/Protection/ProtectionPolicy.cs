using Vahter.Core.Processes;

namespace Vahter.Core.Protection;

/// <summary>
/// Решает, можно ли трогать процесс. Всё, что не удалось понять, под запретом.
/// </summary>
/// <remarks>
/// Причину называет самую точную из тех, что видны: неизвестный признак не прячет того,
/// что процесс лежит в папке Defender или помечен критическим.
/// </remarks>
public sealed class ProtectionPolicy : IProtectionPolicy
{
    // Есть в Терминале Windows, но её же носят с собой другие программы, поэтому чужая папка тут не подделка
    private const string StoreConsoleName = "OpenConsole.exe";

    private readonly IProcessInspector _inspector;
    private readonly int _selfPid;
    private readonly int _sessionId;
    private readonly SystemFolders _folders;
    private readonly HashSet<ProcessKey> _ancestors;
    private readonly bool _mustKnowOwner;

    public ProtectionPolicy(IProcessInspector inspector, ProtectionContext context)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(context);

        _inspector = inspector;
        _selfPid = context.SelfPid;
        _sessionId = context.SessionId;
        _folders = new SystemFolders(context);
        _ancestors = [.. context.Ancestors];
        _mustKnowOwner = context.MustKnowOwner;
    }

    public ProtectionVerdict Check(ProcessKey key, ProcessAction action)
    {
        var facts = _inspector.Inspect(key);
        return facts is null || facts.Key != key
            ? ProtectionVerdict.Refuse(RefusalReason.Unknown)
            : Decide(facts, action);
    }

    /// <summary>Решение по готовым фактам. Ни к чему снаружи не обращается.</summary>
    public ProtectionVerdict Decide(ProcessFacts facts, ProcessAction action)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (!Enum.IsDefined(action))
            return ProtectionVerdict.Refuse(RefusalReason.Unknown);

        if (facts.Key.Pid == _selfPid)
            return ProtectionVerdict.Refuse(RefusalReason.Self);

        if (WithoutFile(facts) is { } kernel)
            return ProtectionVerdict.Refuse(kernel);

        var path = ImagePath.Normalize(facts.ImagePath);
        if (path is not null && _folders.IsVahter(path))
            return ProtectionVerdict.Refuse(RefusalReason.Self);

        var (role, impostor) = path is null ? (null, false) : Recognize(path, facts.ImageName);

        if (role is { } known && Untouchable(known) is { } precise)
            return ProtectionVerdict.Refuse(precise);

        if (facts.IsCritical == true)
            return ProtectionVerdict.Refuse(impostor ? RefusalReason.Impostor : RefusalReason.Critical);

        if (facts.IsProtected == true)
            return ProtectionVerdict.Refuse(RefusalReason.Protected);

        if (facts.SessionId == 0)
            return ProtectionVerdict.Refuse(RefusalReason.Service);

        if (facts.SessionId is { } session && session != _sessionId)
            return ProtectionVerdict.Refuse(RefusalReason.OtherSession);

        // Процесс самой Windows бывает и в сеансе человека
        if (facts.IsOwnedByUser == false)
            return ProtectionVerdict.Refuse(RefusalReason.SystemOwned);

        // Процесс есть, но открыть его Windows не дала: известен только путь
        if (path is not null && facts is { IsCritical: null, IsProtected: null, SessionId: null })
            return ProtectionVerdict.Refuse(impostor ? RefusalReason.Impostor : RefusalReason.SystemOwned);

        if (path is null || facts.IsCritical is null || facts.IsProtected is null || facts.SessionId is null
            || (_mustKnowOwner && facts.IsOwnedByUser is null))
        {
            return ProtectionVerdict.Refuse(RefusalReason.Unknown);
        }

        // Имя при запуске не узнали: файл могли переименовать, и по одному пути системный процесс не отличить
        if (string.IsNullOrWhiteSpace(facts.ImageName) || ImagePath.IsShortName(facts.ImageName))
            return ProtectionVerdict.Refuse(RefusalReason.Unknown);

        // Отказать тут нельзя: тогда вирусу хватило бы назваться svchost
        if (impostor)
        {
            return action is ProcessAction.SetPriority or ProcessAction.SetAffinity or ProcessAction.SetSpeed
                ? ProtectionVerdict.Allow
                : ProtectionVerdict.Confirm(RefusalReason.Impostor);
        }

        return role switch
        {
            SystemRole.Explorer => ForExplorer(action),
            SystemRole.Shell => ForShell(action, canTune: true),
            SystemRole.Audio => ForShell(action, canTune: false),
            _ when _ancestors.Contains(facts.Key) => ForAncestor(action),
            _ => ProtectionVerdict.Allow,
        };
    }

    /// <summary>Процессы ядра и память виртуальных машин: файла у них нет, вместо пути пусто или голое имя.</summary>
    private static RefusalReason? WithoutFile(ProcessFacts facts)
    {
        if (facts.Key.Pid is 0 or 4)
            return RefusalReason.Kernel;

        var path = facts.ImagePath;
        if (path is not null && (path.Contains('\\') || path.Contains('/')))
            return null;

        if (SystemProcesses.Find(facts.ImageName) is { Home: SystemLocation.None } process)
            return Untouchable(process.Role);

        return string.IsNullOrWhiteSpace(path) ? null : RefusalReason.Kernel;
    }

    /// <summary>
    /// Имя берётся и из пути, и при запуске: обновление Windows переименовывает файл работающего процесса,
    /// а имя при запуске остаётся прежним.
    /// </summary>
    private (SystemRole? Role, bool Impostor) Recognize(string path, string imageName)
    {
        var location = _folders.Locate(path);
        if (location == SystemLocation.Defender)
            return (SystemRole.Defender, false);

        var fileName = path[(path.LastIndexOf('\\') + 1)..];
        if (location == SystemLocation.StoreApps && string.Equals(fileName, StoreConsoleName, StringComparison.OrdinalIgnoreCase))
            return (SystemRole.Shell, false);

        var byFile = SystemProcesses.Find(fileName);
        if (byFile is not null && (byFile.Home & location) != 0)
            return (byFile.Role, false);

        var byImage = SystemProcesses.Find(imageName);
        if (byImage is not null && (byImage.Home & location) != 0)
            return (byImage.Role, false);

        return (null, byFile is not null || byImage is not null);
    }

    private static RefusalReason? Untouchable(SystemRole role) => role switch
    {
        SystemRole.Kernel => RefusalReason.Kernel,
        SystemRole.Critical => RefusalReason.Critical,
        SystemRole.Session => RefusalReason.WindowsSession,
        SystemRole.ServiceHost => RefusalReason.ServiceHost,
        SystemRole.Defender => RefusalReason.Defender,
        SystemRole.Updater => RefusalReason.Service,
        SystemRole.VirtualMachine => RefusalReason.VirtualMachine,
        _ => null,
    };

    private static ProtectionVerdict ForExplorer(ProcessAction action) => action switch
    {
        ProcessAction.KillTree => ProtectionVerdict.Refuse(RefusalReason.ExplorerTree),
        ProcessAction.Suspend or ProcessAction.Resume => ProtectionVerdict.Refuse(RefusalReason.Shell),
        _ => ProtectionVerdict.Confirm(RefusalReason.Explorer),
    };

    // Вместе с терминалом закроется и запущенный в нём Vahter, а с замороженным он может встать сам
    private static ProtectionVerdict ForAncestor(ProcessAction action) =>
        action is ProcessAction.Kill or ProcessAction.KillTree or ProcessAction.Suspend
            ? ProtectionVerdict.Confirm(RefusalReason.Ancestor)
            : ProtectionVerdict.Allow;

    private static ProtectionVerdict ForShell(ProcessAction action, bool canTune) => action switch
    {
        ProcessAction.Kill => ProtectionVerdict.Confirm(RefusalReason.Shell),
        ProcessAction.SetPriority or ProcessAction.SetAffinity or ProcessAction.SetSpeed when canTune => ProtectionVerdict.Allow,
        _ => ProtectionVerdict.Refuse(RefusalReason.Shell),
    };
}
