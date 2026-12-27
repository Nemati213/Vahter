using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>Говорит, закрыло бы правило программу. Только спрашивает: сами действия ему недоступны.</summary>
/// <param name="policy">
/// Политика, которая отказывает и тогда, когда не узнать хозяина процесса: так выглядят программы администратора,
/// а их правила не трогают.
/// </param>
public sealed class CloseForecaster(IProtectionPolicy policy)
{
    /// <summary>Сначала то, что от минуты не зависит: о программе, которую нельзя закрыть никогда, так и надо сказать.</summary>
    public CloseForecast Forecast(WatchedProgram program, MonitorFrame frame, FocusSample focus)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(frame);

        if (program.IsManyInside)
            return CloseForecast.ManyInside;
        if (!program.Roots.All(root => policy.Check(root, ProcessAction.KillTree).Allowed))
            return CloseForecast.Protected;
        if (frame.Pressure.Level == PressureLevel.Normal)
            return CloseForecast.EnoughMemory;

        return focus.State switch
        {
            FocusState.Unknown => CloseForecast.FocusUnknown,
            FocusState.Program when IsInside(focus.Key, program, frame) => CloseForecast.InUse,
            _ => CloseForecast.WouldClose,
        };
    }

    /// <summary>Окно бывает не у корня программы, а у его потомка. Но у потомка может быть и своя программа.</summary>
    private static bool IsInside(ProcessKey key, WatchedProgram program, MonitorFrame frame)
    {
        if (!frame.Tree.TryGet(key, out var node))
            return false;

        var roots = frame.Programs.SelectMany(x => x.Roots).ToHashSet();
        while (node is not null && !roots.Contains(node.Key))
            node = node.Parent;
        return node is not null && program.Roots.Contains(node.Key);
    }
}
