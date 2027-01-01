using Microsoft.Win32;
using Vahter.Core.Startup;

namespace Vahter.Native.Startup;

/// <summary>Разделы Run и RunOnce.</summary>
internal static class RunKeys
{
    private const string Windows = @"Microsoft\Windows\CurrentVersion\";
    private const string Software = @"Software\" + Windows;

    // Здесь записи 32-разрядных программ в 64-разрядной Windows
    private const string Software32 = @"Software\WOW6432Node\" + Windows;
    private const string Policies = Software + @"Policies\Explorer\Run";

    public static IReadOnlyList<StartupEntry> ReadUser(RegistryKey user, StartupDecisions decisions) =>
    [
        .. Read(user, "HKCU", Software + "Run", StartupPlace.UserRegistry, decisions),
        .. Read(user, "HKCU", Software + "RunOnce", StartupPlace.UserRegistry, null),
        .. Read(user, "HKCU", Policies, StartupPlace.Policy, null),
    ];

    public static IReadOnlyList<StartupEntry> ReadMachine(RegistryKey machine, StartupDecisions decisions) =>
    [
        .. Read(machine, "HKLM", Software + "Run", StartupPlace.MachineRegistry, decisions),
        .. Read(machine, "HKLM", Software32 + "Run", StartupPlace.MachineRegistry, decisions),
        .. Read(machine, "HKLM", Software + "RunOnce", StartupPlace.MachineRegistry, null),
        .. Read(machine, "HKLM", Software32 + "RunOnce", StartupPlace.MachineRegistry, null),
        .. Read(machine, "HKLM", Policies, StartupPlace.Policy, null),
    ];

    /// <param name="hive">Куст.</param>
    /// <param name="hiveName">Как его называют.</param>
    /// <param name="path">Раздел.</param>
    /// <param name="place">Что это за место.</param>
    /// <param name="decisions">null: для этого раздела «Диспетчер задач» выключателя не даёт.</param>
    private static List<StartupEntry> Read(
        RegistryKey hive, string hiveName, string path, StartupPlace place, StartupDecisions? decisions)
    {
        var entries = new List<StartupEntry>();
        using var key = hive.OpenSubKey(path);
        foreach (var name in key?.GetValueNames() ?? [])
        {
            // Значение без имени Windows не запускает. Переменные среды подставляем сами: в обычных строках их тоже пишут
            if (name.Length == 0 || key!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string { Length: > 0 } command)
                continue;

            var entry = new StartupEntry
            {
                Place = place,
                RawName = name,
                Location = $@"{hiveName}\{path}",

                // Звёздочка и восклицательный знак в RunOnce это пометки для Windows, а не часть имени
                Name = name.TrimStart('!', '*'),
                Command = command,
                IsOn = decisions?.IsOn(place, path.Contains("WOW6432Node", StringComparison.Ordinal), name) ?? true,
                IsOnce = path.EndsWith("RunOnce", StringComparison.Ordinal),
            };
            entries.Add(StartupFiles.Describe(
                entry, StartupCommand.Parse(StartupFiles.Expand(command), StartupFiles.Exists), canRename: true));
        }

        return entries;
    }
}
