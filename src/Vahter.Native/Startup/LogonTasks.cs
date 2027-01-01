using System.Runtime.InteropServices;
using System.Security.Principal;
using Vahter.Core.Startup;
using Windows.Win32.Foundation;
using Windows.Win32.System.TaskScheduler;

namespace Vahter.Native.Startup;

/// <summary>Задачи планировщика, которые срабатывают при входе. Задачи самой Windows пропускаем: их десятки, и это её части.</summary>
internal static unsafe class LogonTasks
{
    private const string WindowsFolder = @"\Microsoft\Windows";

    public static IReadOnlyList<StartupEntry> Read()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string[] accounts = [identity.User!.Value, identity.Name, identity.Name[(identity.Name.LastIndexOf('\\') + 1)..]];

        var service = (ITaskService)new Windows.Win32.System.TaskScheduler.TaskScheduler();
        service.Connect(null, null, null, null);
        var entries = new List<StartupEntry>();
        var name = Marshal.StringToBSTR(@"\");
        try
        {
            service.GetFolder(new BSTR(name), out var root);
            Walk(root, accounts, entries);
        }
        finally
        {
            Marshal.FreeBSTR(name);
        }

        return entries;
    }

    private static void Walk(ITaskFolder folder, string[] accounts, List<StartupEntry> entries)
    {
        folder.GetTasks((int)TASK_ENUM_FLAGS.TASK_ENUM_HIDDEN, out var tasks);
        for (var i = 1; i <= tasks.Count; i++)
        {
            tasks.get_Item(i, out var task);
            if (Describe(task, accounts) is { } entry)
                entries.Add(entry);
        }

        folder.GetFolders(0, out var folders);
        for (var i = 1; i <= folders.Count; i++)
        {
            folders.get_Item(i, out var child);
            if (!Take(child.Path).Equals(WindowsFolder, StringComparison.OrdinalIgnoreCase))
                Walk(child, accounts, entries);
        }
    }

    /// <summary>Строку отдаёт Windows, а освободить её должны мы.</summary>
    private static string Take(BSTR text)
    {
        try
        {
            return text.ToString();
        }
        finally
        {
            Marshal.FreeBSTR((nint)text.Value);
        }
    }

    private static StartupEntry? Describe(IRegisteredTask task, string[] accounts)
    {
        string path, xml;
        bool isEnabled;
        try
        {
            (path, xml, isEnabled) = (Take(task.Path), Take(task.Xml), task.Enabled);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException)
        {
            // Задачу удалили, пока читали список, или её описание испорчено
            return null;
        }

        if (StartupTask.Parse(xml, accounts) is not { } startup)
            return null;

        var entry = new StartupEntry
        {
            Place = StartupPlace.Scheduler,
            RawName = path,
            Location = path[..Math.Max(1, path.LastIndexOf('\\'))],
            Name = StartupTask.NameOf(path),
            Command = startup.Command is null ? null : $"{startup.Command} {startup.Arguments}".TrimEnd(),
            IsOn = isEnabled && startup.IsOn,
        };

        // Кавычки вокруг пути в задаче не нужны, но их всё равно ставят
        return startup.Command is { } command
            ? StartupFiles.Describe(entry, new StartupCommand(StartupFiles.Expand(command).Trim('"'), startup.Arguments), canRename: false)
            : entry;
    }
}
