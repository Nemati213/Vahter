namespace Vahter.Core.Rules;

/// <summary>Можно ли правилу закрыть программу прямо сейчас.</summary>
public enum CloseForecast
{
    WouldClose,

    /// <summary>Памяти хватало, и закрывать было незачем.</summary>
    EnoughMemory,

    /// <summary>
    /// Экран погашен, заблокирован или занят игрой, либо за компьютером давно никого нет: предупреждение никто не увидит
    /// и отменить не сможет.
    /// </summary>
    NobodyWatching,

    /// <summary>Человек в это время работал в ней.</summary>
    InUse,

    /// <summary>Работал ли в ней человек, узнать не удалось.</summary>
    FocusUnknown,

    /// <summary>node, java, cmd: по имени файла не понять, что внутри.</summary>
    ManyInside,

    /// <summary>Политика защиты отказала или хочет сначала спросить человека. Правило за него не отвечает.</summary>
    Protected,
}

/// <summary>О чём запись.</summary>
public enum RuleStep
{
    Triggered,

    Closed,

    /// <summary>Часть процессов осталась: Windows не дала или вмешалась политика.</summary>
    PartlyClosed,

    NotClosed,

    /// <summary>Человек нажал «Не закрывать».</summary>
    Cancelled,
}

/// <summary>Правило сработало или довело дело до конца. Хранит всё, что нужно для показа: само правило могут потом изменить.</summary>
public sealed record RuleTrigger
{
    public required DateTime AtUtc { get; init; }

    public required string ProgramName { get; init; }

    public string? ProgramPath { get; init; }

    /// <summary>Предел своего правила про память. null: сработало другое.</summary>
    public long? LimitBytes { get; init; }

    /// <summary>Сколько надо было продержаться выше предела.</summary>
    public TimeSpan HeldFor { get; init; }

    /// <summary>На сколько выросла за <see cref="GrowthRule.Window"/>. Ноль у своего правила.</summary>
    public long GrowthBytes { get; init; }

    public required long PrivateBytes { get; init; }

    /// <summary>Сколько было в оперативке: больше этого закрытие не освободило бы.</summary>
    public required long WorkingSetBytes { get; init; }

    /// <summary>null: запись не о памяти, и закрывать никого не собирались.</summary>
    public CloseForecast? Close { get; init; }

    /// <summary>Что правило должно было сделать.</summary>
    public RuleReaction Reaction { get; init; }

    public RuleStep Step { get; init; }

    /// <summary>Сработало <see cref="BackgroundRule"/>. null: другое правило.</summary>
    public BackgroundNote? Background { get; init; }

    /// <summary>Сработало своё правило про процессор. null: другое правило.</summary>
    public CpuNote? Cpu { get; init; }

    /// <summary>Закрыт запрещённый запуск. null: другое правило.</summary>
    public LaunchNote? Launch { get; init; }
}

/// <summary>Что записано о запрещённом запуске.</summary>
public sealed record LaunchNote
{
    /// <summary>Какая программа её открыла. null: сам человек или Windows.</summary>
    public string? StartedBy { get; init; }
}

/// <summary>Что записано о программе, которая долго занимала процессор. Проценты это доли всей машины.</summary>
public sealed record CpuNote
{
    /// <summary>Предел из правила.</summary>
    public required double LimitPercent { get; init; }

    /// <summary>Сколько она занимала в среднем, пока была выше предела.</summary>
    public required double AveragePercent { get; init; }
}
