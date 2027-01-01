using System.Text.Json.Serialization;
using Vahter.Core.History;

namespace Vahter.Core.Rules;

/// <summary>За чем следит своё правило.</summary>
public enum RuleKind
{
    Memory,
    Cpu,
    Launch,
}

/// <summary>Каждого вида у программы не больше одного правила.</summary>
/// <param name="Kind">За чем оно следит.</param>
/// <param name="Program">Ключ программы.</param>
public readonly record struct RuleKey(RuleKind Kind, string Program);

/// <summary>Правило, которое человек завёл сам для одной программы.</summary>
/// <param name="Program">Какая программа. Ключ не меняется при её обновлении.</param>
/// <param name="IsOn">Выключенное правило остаётся в списке.</param>
public abstract record OwnRule(UsageProgram Program, bool IsOn)
{
    [JsonIgnore]
    public abstract RuleKey Key { get; }
}

/// <summary>Программа держится выше предела дольше такого времени.</summary>
/// <param name="HoldFor">Сколько она должна продержаться выше предела.</param>
/// <param name="Reaction">Что делать, когда сработало.</param>
public abstract record HeldRule(UsageProgram Program, TimeSpan HoldFor, bool IsOn, RuleReaction Reaction)
    : OwnRule(Program, IsOn);

/// <summary>«Программа держит больше стольких байт дольше такого времени».</summary>
/// <param name="Bytes">Предел выделенной памяти: в оперативке бывает в десять раз меньше, остальное Windows убрала на диск.</param>
public sealed record LimitRule(
    UsageProgram Program, long Bytes, TimeSpan HoldFor, bool IsOn, RuleReaction Reaction = RuleReaction.Record)
    : HeldRule(Program, HoldFor, IsOn, Reaction)
{
    [JsonIgnore]
    public override RuleKey Key => new(RuleKind.Memory, Program.Key);
}

/// <summary>
/// «Программа занимает больше такой доли процессора дольше такого времени». Записывает или предупреждает, а закрывать не умеет:
/// <see cref="RuleCloser"/> закрывает, только когда не хватает памяти.
/// </summary>
/// <param name="Percent">Доля всей машины, от 0 до 100. Одно полностью занятое ядро из 16 это около 6.</param>
public sealed record CpuRule(
    UsageProgram Program, double Percent, TimeSpan HoldFor, bool IsOn, RuleReaction Reaction = RuleReaction.Record)
    : HeldRule(Program, HoldFor, IsOn, Reaction)
{
    [JsonIgnore]
    public override RuleKey Key => new(RuleKind.Cpu, Program.Key);
}

/// <summary>«Эту программу не запускать». Новый запуск закрывает <see cref="LaunchGuard"/>, сразу и без минуты на отмену.</summary>
public sealed record BanRule(UsageProgram Program, bool IsOn) : OwnRule(Program, IsOn)
{
    [JsonIgnore]
    public override RuleKey Key => new(RuleKind.Launch, Program.Key);
}
