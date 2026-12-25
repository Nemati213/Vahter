using Vahter.Core.Processes;

namespace Vahter.Core.Protection;

/// <summary>Из каких программ запущен процесс. Нужно, чтобы не закрыть «Вахтера» вместе с терминалом, где он запущен.</summary>
public static class ProcessAncestors
{
    /// <summary>
    /// Родитель первым. Проводник и службы не входят: они запускают всех, вместе с ними «Вахтер» не закроется,
    /// и у них свои правила.
    /// </summary>
    public static IReadOnlyList<ProcessKey> Find(ProcessSnapshot snapshot, ProcessKey process)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var byPid = new Dictionary<int, ProcessSample>();
        foreach (var sample in snapshot.Processes)
            byPid[sample.Key.Pid] = sample;

        var ancestors = new List<ProcessKey>();
        if (!byPid.TryGetValue(process.Pid, out var current) || current.Key != process)
            return ancestors;

        while (byPid.TryGetValue(current.ParentPid, out var parent)
            && parent.Key != process
            && !ancestors.Contains(parent.Key)
            // Младше ребёнка: PID родителя достался другому процессу
            && parent.Key.CreateTime <= current.Key.CreateTime
            && !StartsEveryone(parent))
        {
            ancestors.Add(parent.Key);
            current = parent;
        }

        return ancestors;
    }

    private static bool StartsEveryone(ProcessSample process) =>
        process.SessionId == 0
        || SystemProcesses.Find(process.ImageName) is { Role: SystemRole.Explorer or SystemRole.ServiceHost };
}
