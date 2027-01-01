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
/// <param name="Limits">Свои правила про память, не больше одного на программу.</param>
/// <param name="OnGrowth">Что делать по готовому правилу.</param>
/// <param name="IsBackgroundOn">
/// Включено ли готовое правило <see cref="BackgroundRule"/>. Само оно только записывает, менять приоритеты разрешает
/// <see cref="IsSlowingOn"/>.
/// </param>
public sealed record RuleSet(
    bool IsGrowthOn, IReadOnlyList<LimitRule> Limits, RuleReaction OnGrowth = RuleReaction.Record, bool IsBackgroundOn = true)
{
    /// <summary>Готовые правила включены сразу, но только записывают: предупреждать и закрывать разрешает человек.</summary>
    public static readonly RuleSet Default = new(IsGrowthOn: true, []);

    /// <summary>Разрешил ли человек правилу <see cref="BackgroundRule"/> менять приоритеты. Без самого правила ничего не значит.</summary>
    public bool IsSlowingOn { get; init; }

    /// <summary>Свои правила про процессор, не больше одного на программу. В файле прежних версий их нет, и сюда приходит null.</summary>
    public IReadOnlyList<CpuRule> CpuLimits { get; init => field = value ?? []; } = [];

    /// <summary>Кому человек включил экономичный режим. По умолчанию никому.</summary>
    public IReadOnlyList<EcoProgram> EcoPrograms { get; init => field = value ?? []; } = [];

    /// <summary>Чей запуск человек запретил.</summary>
    public IReadOnlyList<BanRule> Bans { get; init => field = value ?? []; } = [];

    public OwnRule? Find(RuleKey key) => key.Kind switch
    {
        RuleKind.Cpu => CpuLimits.FirstOrDefault(rule => rule.Key == key),
        RuleKind.Launch => Bans.FirstOrDefault(rule => rule.Key == key),
        _ => Limits.FirstOrDefault(rule => rule.Key == key),
    };

    /// <summary>Добавляет правило или заменяет прежнее того же вида для той же программы, не меняя его места.</summary>
    public RuleSet With(OwnRule rule) => rule switch
    {
        LimitRule limit => this with { Limits = Put(Limits, limit) },
        CpuRule cpu => this with { CpuLimits = Put(CpuLimits, cpu) },
        BanRule ban => this with { Bans = Put(Bans, ban) },
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    public RuleSet Without(RuleKey key) => key.Kind switch
    {
        RuleKind.Cpu => this with { CpuLimits = [.. CpuLimits.Where(rule => rule.Key != key)] },
        RuleKind.Launch => this with { Bans = [.. Bans.Where(rule => rule.Key != key)] },
        _ => this with { Limits = [.. Limits.Where(rule => rule.Key != key)] },
    };

    private static IReadOnlyList<T> Put<T>(IReadOnlyList<T> rules, T rule)
        where T : OwnRule =>
        rules.Any(x => x.Key == rule.Key) ? [.. rules.Select(x => x.Key == rule.Key ? rule : x)] : [.. rules, rule];
}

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
