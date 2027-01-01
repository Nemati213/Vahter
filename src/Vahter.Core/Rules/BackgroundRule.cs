namespace Vahter.Core.Rules;

/// <summary>
/// Готовое правило «Не давать фону тормозить»: процессор забит, и тяжёлую фоновую работу пора притормозить.
/// Пока человек не разрешил, правило только записывает, что сделало бы. Числа подобраны по истории двух дней, записи должны их уточнить.
/// </summary>
public static class BackgroundRule
{
    /// <summary>С такой загрузки всей машины процессор забит.</summary>
    public const double BusyPercent = 85;

    /// <summary>Столько он должен быть забит подряд. Столько же должна продержаться и сама тяжёлая работа.</summary>
    public static readonly TimeSpan BusyFor = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Доля всей машины, с которой работа тяжёлая. Лёгких не трогаем: на забитом процессоре притормозить их значит почти остановить.
    /// </summary>
    public const double HeavyPercent = 5;

    /// <summary>Процессор освободился, когда загрузка ниже этой. Разрыв с <see cref="BusyPercent"/> нужен, чтобы правило не мигало.</summary>
    public const double CalmPercent = 60;

    /// <summary>Сколько загрузка должна держаться ниже <see cref="CalmPercent"/>.</summary>
    public static readonly TimeSpan CalmFor = TimeSpan.FromSeconds(30);
}

/// <summary>Можно ли притормозить фоновую работу прямо сейчас.</summary>
public enum SlowForecast
{
    WouldSlow,

    /// <summary>Политика защиты отказала или хочет сначала спросить человека. Правило за него не отвечает.</summary>
    Protected,

    /// <summary>Приоритет уже не обычный: программа управляет им сама или его сменил человек.</summary>
    OwnPriority,

    /// <summary>Экран погашен или заблокирован: ускорять не для кого.</summary>
    NobodyAtScreen,

    /// <summary>Какая программа активна, узнать не удалось.</summary>
    FocusUnknown,

    /// <summary>Это часть программы, в которой человек работает.</summary>
    InUse,

    /// <summary>Играет или записывает звук: музыка, созвон.</summary>
    Sound,

    /// <summary>Идёт ли звук, узнать не удалось.</summary>
    SoundUnknown,
}

/// <summary>Почему приоритет пора вернуть.</summary>
public enum SlowEnd
{
    /// <summary>Процессор освободился.</summary>
    CalmedDown,

    /// <summary>Человек открыл эту программу.</summary>
    Opened,

    NobodyAtScreen,

    /// <summary>В ней начался звук.</summary>
    Sound,

    /// <summary>Работа закончилась сама, возвращать уже некому.</summary>
    Exited,

    /// <summary>Ноутбук спал.</summary>
    Slept,

    /// <summary>Человек выключил правило или забрал разрешение.</summary>
    SwitchedOff,

    /// <summary>Сам Vahter закрывается.</summary>
    VahterClosed,
}

/// <summary>Что правило сделало на самом деле.</summary>
public enum SlowResult
{
    /// <summary>Только записало: разрешения менять приоритеты нет.</summary>
    Recorded,

    Slowed,

    /// <summary>Понизить приоритет не вышло никому.</summary>
    Failed,
}

/// <summary>Что записано о фоновой работе. Проценты это доли всей машины.</summary>
public sealed record BackgroundNote
{
    /// <summary>Сколько процессора брала сама работа.</summary>
    public required double CpuPercent { get; init; }

    /// <summary>Сколько было занято всего.</summary>
    public required double TotalCpuPercent { get; init; }

    /// <summary>Какая программа её запустила. null: никакая, это программа сама по себе.</summary>
    public string? StartedBy { get; init; }

    public required SlowForecast Slow { get; init; }

    /// <summary>В записях пробы этого поля нет.</summary>
    public SlowResult Result { get; init; }

    /// <summary>null: это начало, а не конец.</summary>
    public SlowEnd? End { get; init; }

    /// <summary>Сколько работа пробыла приторможенной или пробыла бы. Ноль, пока <see cref="End"/> пуст.</summary>
    public TimeSpan Lasted { get; init; }
}
