using Microsoft.Win32;
using Vahter.Core.Startup;

namespace Vahter.Native.Startup;

/// <summary>Что человек выключил в «Диспетчере задач» или «Параметрах». Сама запись автозагрузки при этом остаётся на месте.</summary>
internal sealed class StartupDecisions(RegistryKey user, RegistryKey machine)
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    /// <param name="place">Откуда запись.</param>
    /// <param name="is32">Запись из раздела для 32-разрядных программ.</param>
    /// <param name="name">Имя значения или файла ярлыка.</param>
    public bool IsOn(StartupPlace place, bool is32, string name)
    {
        var (hive, key) = place switch
        {
            StartupPlace.UserRegistry => (user, "Run"),
            StartupPlace.MachineRegistry => (machine, is32 ? "Run32" : "Run"),
            StartupPlace.UserFolder => (user, "StartupFolder"),
            StartupPlace.CommonFolder => (machine, "StartupFolder"),
            _ => throw new ArgumentOutOfRangeException(nameof(place)),
        };

        // Нечётный первый байт: выключено. Записи нет: этого не трогали
        using var decisions = hive.OpenSubKey(Root + key);
        return decisions?.GetValue(name) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
    }
}
