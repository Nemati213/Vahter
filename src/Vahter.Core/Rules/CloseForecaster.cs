using Vahter.Core.Desktop;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>Говорит, можно ли правилу закрыть программу. Только спрашивает: сами действия ему недоступны.</summary>
/// <param name="policy">
/// Политика, которая отказывает и тогда, когда не узнать хозяина процесса: так выглядят программы администратора,
/// а их правила не трогают.
/// </param>
/// <param name="attention">Увидит ли кто-нибудь предупреждение.</param>
public sealed class CloseForecaster(IProtectionPolicy policy, IScreenAttention attention)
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
        if (!attention.CanSeeWarning())
            return CloseForecast.NobodyWatching;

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

        var roots = AllRoots(frame);
        while (node is not null && !roots.Contains(node.Key))
            node = node.Parent;
        return node is not null && program.Roots.Contains(node.Key);
    }

    /// <summary>Все процессы программы. Вложенная в неё чужая программа, например запущенный ею проводник, сюда не входит.</summary>
    internal static IReadOnlyList<ProcessNode> Members(WatchedProgram program, MonitorFrame frame)
    {
        var roots = AllRoots(frame);
        var members = new List<ProcessNode>();
        var pending = new Stack<ProcessNode>();
        foreach (var key in program.Roots)
        {
            if (frame.Tree.TryGet(key, out var root))
                pending.Push(root);
        }

        while (pending.TryPop(out var node))
        {
            members.Add(node);
            foreach (var child in node.Children)
            {
                if (!roots.Contains(child.Key))
                    pending.Push(child);
            }
        }

        return members;
    }

    internal static HashSet<ProcessKey> AllRoots(MonitorFrame frame) => frame.Programs.SelectMany(x => x.Roots).ToHashSet();
}
