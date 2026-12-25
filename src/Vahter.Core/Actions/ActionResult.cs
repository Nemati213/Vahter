using Vahter.Core.Protection;

namespace Vahter.Core.Actions;

public enum ActionOutcome
{
    Done,
    Refused,
    NeedsConfirmation,
    AlreadyExited,
    AccessDenied,
    Failed,
}

/// <summary>Чем кончилось действие. Отказ и «уже завершился» здесь обычные ответы, а не исключения.</summary>
/// <param name="Outcome">Исход.</param>
/// <param name="Reason">Причина отказа или запроса подтверждения.</param>
/// <param name="ErrorCode">Код Windows при сбое. Только для журнала, человеку не показывать.</param>
public readonly record struct ActionResult(ActionOutcome Outcome, RefusalReason Reason = RefusalReason.None, int ErrorCode = 0)
{
    public static readonly ActionResult Done = new(ActionOutcome.Done);
    public static readonly ActionResult AlreadyExited = new(ActionOutcome.AlreadyExited);
    public static readonly ActionResult AccessDenied = new(ActionOutcome.AccessDenied);

    public bool Succeeded => Outcome == ActionOutcome.Done;

    public static ActionResult Refused(RefusalReason reason) => new(ActionOutcome.Refused, reason);

    public static ActionResult NeedsConfirmation(RefusalReason reason) => new(ActionOutcome.NeedsConfirmation, reason);

    public static ActionResult Failed(int errorCode) => new(ActionOutcome.Failed, RefusalReason.None, errorCode);
}
