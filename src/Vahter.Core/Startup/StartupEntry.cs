namespace Vahter.Core.Startup;

/// <summary>Откуда программа запускается при входе в Windows.</summary>
public enum StartupPlace
{
    /// <summary>Раздел Run в реестре, только для этого человека.</summary>
    UserRegistry,

    /// <summary>То же для всех, кто входит в этот компьютер.</summary>
    MachineRegistry,

    UserFolder,

    CommonFolder,

    StoreApp,

    Scheduler,

    /// <summary>Групповая политика. Обычно её задаёт администратор организации.</summary>
    Policy,
}

/// <summary>Одна запись автозагрузки. Только для показа: менять автозагрузку здесь нечем.</summary>
public sealed record StartupEntry
{
    public required StartupPlace Place { get; init; }

    /// <summary>Как запись названа в самой Windows: имя значения, путь задачи, имя ярлыка.</summary>
    public required string RawName { get; init; }

    /// <summary>Где именно она лежит. Вместе с <see cref="RawName"/> не повторяется.</summary>
    public required string Location { get; init; }

    /// <summary>Имя для человека.</summary>
    public required string Name { get; init; }

    /// <summary>Что запускается, как записано в Windows. null: это не программа, а часть другой.</summary>
    public string? Command { get; init; }

    /// <summary>Полный путь к файлу. null, если его не узнать.</summary>
    public string? Path { get; init; }

    public string? Company { get; init; }

    /// <summary>false: выключено человеком, самой программой или политикой.</summary>
    public required bool IsOn { get; init; }

    /// <summary>Запустится один раз, и запись исчезнет.</summary>
    public bool IsOnce { get; init; }

    /// <summary>Файла на диске уже нет: запись осталась от удалённой программы.</summary>
    public bool IsFileMissing { get; init; }

    /// <summary>
    /// По каким ключам <see cref="Usage.ProgramIdentity"/> узнать её среди работающих. Пусто, если по файлу не понять, что внутри.
    /// </summary>
    public IReadOnlyList<string> ProgramKeys { get; init; } = [];

    /// <summary>Не повторяется и не меняется между чтениями. Не разбирать и не показывать.</summary>
    public string Id => $"{Location}|{RawName}";
}

/// <param name="Entries">Что нашлось.</param>
/// <param name="Unread">Что прочитать не вышло. Молчать об этом нельзя: список выглядел бы полным.</param>
public sealed record StartupReport(IReadOnlyList<StartupEntry> Entries, IReadOnlyList<StartupPlace> Unread);

/// <summary>Читает автозагрузку. Ничего в ней не меняет.</summary>
public interface IStartupSource
{
    /// <summary>Каждый раз читает заново, это занимает доли секунды: не в потоке интерфейса. Исключений не бросает.</summary>
    StartupReport Read();
}
