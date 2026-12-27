using Vahter.Core.History;

namespace Vahter.Core.Rules;

/// <summary>Что делать, когда правило сработало. Записывает оно всегда.</summary>
public enum RuleReaction
{
    /// <summary>Только записать. Так начинает каждое правило.</summary>
    Record,

    Warn,

    /// <summary>Предупредить и через минуту закрыть, если можно и если человек не отменил.</summary>
    Close,
}

/// <summary>Правила, которые включил человек. Не меняется: любая правка даёт новый набор.</summary>
/// <param name="IsGrowthOn">Включено ли готовое правило <see cref="GrowthRule"/>.</param>
/// <param name="Limits">Свои правила, не больше одного на программу.</param>
/// <param name="OnGrowth">Что делать по готовому правилу.</param>
/// <param name="IsBackgroundOn">
/// Включена ли проба <see cref="BackgroundRule"/>. Разрешения менять приоритеты этот флажок не даёт: оно будет отдельным.
/// </param>
public sealed record RuleSet(
    bool IsGrowthOn, IReadOnlyList<LimitRule> Limits, RuleReaction OnGrowth = RuleReaction.Record, bool IsBackgroundOn = true)
{
    /// <summary>Готовые правила включены сразу, но только записывают: предупреждать и закрывать разрешает человек.</summary>
    public static readonly RuleSet Default = new(IsGrowthOn: true, []);

    /// <summary>Добавляет правило или заменяет прежнее для той же программы, не меняя его места.</summary>
    public RuleSet With(LimitRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return Limits.Any(x => x.Program.Key == rule.Program.Key)
            ? this with { Limits = [.. Limits.Select(x => x.Program.Key == rule.Program.Key ? rule : x)] }
            : this with { Limits = [.. Limits, rule] };
    }

    public RuleSet Without(string programKey) => this with { Limits = [.. Limits.Where(x => x.Program.Key != programKey)] };
}

/// <summary>«Программа держит больше стольких байт дольше такого времени».</summary>
/// <param name="Program">Какая программа. Ключ не меняется при её обновлении.</param>
/// <param name="Bytes">Предел выделенной памяти: в оперативке бывает в десять раз меньше, остальное Windows убрала на диск.</param>
/// <param name="HoldFor">Сколько она должна продержаться выше предела.</param>
/// <param name="IsOn">Выключенное правило остаётся в списке.</param>
/// <param name="Reaction">Что делать, когда сработало.</param>
public sealed record LimitRule(
    UsageProgram Program, long Bytes, TimeSpan HoldFor, bool IsOn, RuleReaction Reaction = RuleReaction.Record);

/// <summary>
/// Готовое правило «Программа разрослась». Смотрит на рост, а не на размер: большая, но ровная программа не мешает.
/// Числа подобраны по истории одного дня, проба должна их уточнить.
/// </summary>
public static class GrowthRule
{
    /// <summary>На сколько выросла выделенная память.</summary>
    public const long Bytes = 2L << 30;

    /// <summary>За какое время. Рост считается от самого низкого места внутри него.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>Сколько выросшая программа должна продержаться.</summary>
    public static readonly TimeSpan HoldFor = TimeSpan.FromMinutes(5);

    /// <summary>Столько после запуска программа только набирает своё, это не рост.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(10);
}
