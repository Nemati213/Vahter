using Vahter.Core.History;

namespace Vahter.Core.Rules;

/// <summary>Правила, которые включил человек. Не меняется: любая правка даёт новый набор.</summary>
/// <param name="IsGrowthOn">Включено ли готовое правило <see cref="GrowthRule"/>.</param>
/// <param name="Limits">Свои правила, не больше одного на программу.</param>
public sealed record RuleSet(bool IsGrowthOn, IReadOnlyList<LimitRule> Limits)
{
    /// <summary>
    /// Готовое правило включено сразу: пока все правила пробные, оно только записывает.
    /// Прежде чем правила начнут действовать, это решение надо принять заново.
    /// </summary>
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
public sealed record LimitRule(UsageProgram Program, long Bytes, TimeSpan HoldFor, bool IsOn);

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
