namespace Vahter.Core.Protection;

public enum VerdictKind
{
    Refused,
    NeedsConfirmation,
    Allowed,
}

/// <summary>Решение политики. Значение по умолчанию означает отказ.</summary>
public readonly record struct ProtectionVerdict(VerdictKind Kind, RefusalReason Reason)
{
    public static readonly ProtectionVerdict Allow = new(VerdictKind.Allowed, RefusalReason.None);

    public bool Allowed => Kind == VerdictKind.Allowed;

    public static ProtectionVerdict Refuse(RefusalReason reason) => new(VerdictKind.Refused, reason);

    public static ProtectionVerdict Confirm(RefusalReason reason) => new(VerdictKind.NeedsConfirmation, reason);
}
