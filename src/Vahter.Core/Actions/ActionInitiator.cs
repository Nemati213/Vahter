namespace Vahter.Core.Actions;

public enum InitiatorKind
{
    User,
    Rule,
}

/// <summary>По чьей команде сделано действие.</summary>
public sealed record ActionInitiator(InitiatorKind Kind, string? RuleName = null)
{
    public static readonly ActionInitiator User = new(InitiatorKind.User);

    public static ActionInitiator Rule(string name) => new(InitiatorKind.Rule, name);
}
