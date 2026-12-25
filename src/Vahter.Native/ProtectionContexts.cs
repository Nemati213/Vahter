using Microsoft.Win32;
using Vahter.Core.Protection;

namespace Vahter.Native;

/// <summary>Собирает для политики всё, что надо знать о компьютере и о самом «Вахтере».</summary>
public static class ProtectionContexts
{
    /// <summary>Звать один раз при запуске: ни папки, ни предки потом не меняются.</summary>
    public static ProtectionContext Create()
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        var snapshot = source.Capture();
        var self = snapshot.Processes.Single(x => x.Key == CurrentProcessKey.Get());

        return new ProtectionContext(
            self.Key.Pid,
            self.SessionId,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ReadProgramData())
        {
            Ancestors = ProcessAncestors.Find(snapshot, self.Key),
        };
    }

    /// <summary>
    /// Готовая функция Windows подставляет в этот путь переменную среды SystemDrive, а её может подменить тот,
    /// кто запустил «Вахтера». Поэтому диск берётся из папки Windows: она от среды не зависит.
    /// </summary>
    private static string ReadProgramData()
    {
        const string Variable = "%SystemDrive%";
        var drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!.TrimEnd('\\');

        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        var folder = list?.GetValue("ProgramData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        return string.IsNullOrWhiteSpace(folder)
            ? drive + @"\ProgramData"
            : folder.Replace(Variable, drive, StringComparison.OrdinalIgnoreCase);
    }
}
