namespace Vahter.Core.Rules;

/// <summary>Закрыл бы Vahter программу, будь правило настоящим.</summary>
public enum CloseForecast
{
    WouldClose,

    /// <summary>Памяти хватало, и закрывать было незачем.</summary>
    EnoughMemory,

    /// <summary>Человек в это время работал в ней.</summary>
    InUse,

    /// <summary>Работал ли в ней человек, узнать не удалось.</summary>
    FocusUnknown,

    /// <summary>node, java, cmd: по имени файла не понять, что внутри.</summary>
    ManyInside,

    /// <summary>Политика защиты отказала или хочет сначала спросить человека. Правило за него не отвечает.</summary>
    Protected,
}

/// <summary>Одно срабатывание в пробном режиме. Хранит всё, что нужно для показа: само правило могут потом изменить.</summary>
public sealed record RuleTrigger
{
    public required DateTime AtUtc { get; init; }

    public required string ProgramName { get; init; }

    public string? ProgramPath { get; init; }

    /// <summary>Предел своего правила. null: сработало готовое <see cref="GrowthRule"/>.</summary>
    public long? LimitBytes { get; init; }

    /// <summary>Сколько надо было продержаться выше предела.</summary>
    public TimeSpan HeldFor { get; init; }

    /// <summary>На сколько выросла за <see cref="GrowthRule.Window"/>. Ноль у своего правила.</summary>
    public long GrowthBytes { get; init; }

    public required long PrivateBytes { get; init; }

    /// <summary>Сколько было в оперативке: больше этого закрытие не освободило бы.</summary>
    public required long WorkingSetBytes { get; init; }

    public required CloseForecast Close { get; init; }
}
