using System.Text.Json.Serialization;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Journal;

/// <summary>Запись журнала в том виде, в каком она лежит на диске.</summary>
internal sealed record JournalLine(
    DateTime At,
    ProcessAction Action,
    int Pid,
    long CreateTime,
    string? Name,
    string? Path,
    InitiatorKind By,
    string? Rule,
    ActionOutcome Outcome,
    RefusalReason Reason,
    int ErrorCode,
    string? Argument)
{
    public static JournalLine From(JournalEntry entry) => new(
        entry.AtUtc,
        entry.Action,
        entry.Target.Pid,
        entry.Target.CreateTime,
        entry.TargetName,
        entry.TargetPath,
        entry.Initiator.Kind,
        entry.Initiator.RuleName,
        entry.Result.Outcome,
        entry.Result.Reason,
        entry.Result.ErrorCode,
        entry.Argument);

    public JournalEntry ToEntry() => new()
    {
        AtUtc = At,
        Action = Action,
        Target = new ProcessKey(Pid, CreateTime),
        TargetName = Name,
        TargetPath = Path,
        Initiator = new ActionInitiator(By, Rule),
        Result = new ActionResult(Outcome, Reason, ErrorCode),
        Argument = Argument,
    };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(JournalLine))]
internal sealed partial class JournalJson : JsonSerializerContext;
