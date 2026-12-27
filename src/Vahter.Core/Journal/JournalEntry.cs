using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Journal;

/// <summary>Одна запись: что сделали, с кем, по чьей команде и чем кончилось.</summary>
public sealed record JournalEntry
{
    public required DateTime AtUtc { get; init; }

    public required ProcessAction Action { get; init; }

    public required ProcessKey Target { get; init; }

    public string? TargetName { get; init; }

    public string? TargetPath { get; init; }

    public required ActionInitiator Initiator { get; init; }

    public required ActionResult Result { get; init; }

    /// <summary>Параметр действия: новый приоритет, маска ядер или режим.</summary>
    public string? Argument { get; init; }
}
