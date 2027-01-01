using Microsoft.Win32;
using Vahter.Core.Startup;

namespace Vahter.Native.Startup;

/// <summary>
/// Читает автозагрузку оттуда же, откуда её берёт Windows: реестр, папки «Автозагрузка», приложения из Магазина и планировщик.
/// Только читает: разделы реестра открыты без права записи.
/// </summary>
public sealed class StartupSource : IStartupSource
{
    public StartupReport Read()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        var user = Registry.CurrentUser;
        var decisions = new StartupDecisions(user, machine);

        var entries = new List<StartupEntry>();
        var unread = new List<StartupPlace>();
        Add([StartupPlace.UserRegistry], () => RunKeys.ReadUser(user, decisions));
        Add([StartupPlace.MachineRegistry], () => RunKeys.ReadMachine(machine, decisions));
        Add([StartupPlace.UserFolder], () => StartupFolder.Read(
            StartupPlace.UserFolder, Environment.GetFolderPath(Environment.SpecialFolder.Startup), decisions));
        Add([StartupPlace.CommonFolder], () => StartupFolder.Read(
            StartupPlace.CommonFolder, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), decisions));
        Add([StartupPlace.StoreApp], () => StoreApps.Read(user));
        Add([StartupPlace.Scheduler], LogonTasks.Read);
        return new StartupReport(entries, unread);

        void Add(StartupPlace[] places, Func<IReadOnlyList<StartupEntry>> read)
        {
            try
            {
                entries.AddRange(read());
            }
#pragma warning disable CA1031 // Одно место не прочиталось: остальные показать всё равно надо, а о пропаже сказать
            catch (Exception)
#pragma warning restore CA1031
            {
                unread.AddRange(places);
            }
        }
    }
}
