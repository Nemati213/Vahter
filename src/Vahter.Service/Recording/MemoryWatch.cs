using System.ComponentModel;
using Vahter.Core.History;
using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Programs;

namespace Vahter.Service.Recording;

/// <summary>Замечает, когда памяти стало не хватать, и записывает, кто её занял.</summary>
/// <param name="memory">Память машины.</param>
/// <param name="evaluator">Тот же расчёт, что и в окне Vahter: событие в истории совпадёт с предупреждением.</param>
/// <param name="programsOf">Программы из снимка. Дорого, поэтому зовётся только в сам момент нехватки.</param>
internal sealed class MemoryWatch(
    IMemoryStatusSource memory,
    IMemoryPressureEvaluator evaluator,
    Func<ProcessSnapshot, IReadOnlyList<ProgramSummary>> programsOf)
{
    private PressureLevel _level;

    /// <returns>Событие, если стало хуже, чем было. Пока нехватка длится, второго не будет.</returns>
    public MemoryEvent? Check(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        MemoryStatus status;
        try
        {
            status = memory.Read();
        }
        catch (Win32Exception)
        {
            return null;
        }

        var level = evaluator.Evaluate(status, []).Level;
        var worse = level > _level;
        _level = level;
        if (!worse)
            return null;

        var culprits = evaluator.Evaluate(status, programsOf(snapshot)).Culprits;
        return new MemoryEvent(
            snapshot.CapturedAtUtc,
            status.AvailablePhysical,
            status.CommitTotal,
            status.CommitLimit,
            [.. culprits.Select(x => new MemoryEventCulprit(x.Program.ImageName, x.Bytes))]);
    }
}
