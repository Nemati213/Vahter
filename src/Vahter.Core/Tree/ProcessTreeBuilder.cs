using Vahter.Core.Processes;

namespace Vahter.Core.Tree;

public sealed class ProcessTreeBuilder : IProcessTreeBuilder
{
    // Registry и Secure System созданы раньше, чем System получил время создания
    private const int SystemPid = 4;

    private readonly TimeProvider _time;
    private readonly int _logicalProcessorCount;

    public ProcessTreeBuilder(TimeProvider time, int logicalProcessorCount)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(logicalProcessorCount);

        _time = time;
        _logicalProcessorCount = logicalProcessorCount;
    }

    public ProcessTree Build(ProcessSnapshot? previous, ProcessSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);

        var elapsed = previous is null ? TimeSpan.Zero : _time.GetElapsedTime(previous.Timestamp, current.Timestamp);
        var before = new Dictionary<ProcessKey, ProcessSample>();
        if (previous is not null && elapsed > TimeSpan.Zero)
        {
            foreach (var sample in previous.Processes)
                before[sample.Key] = sample;
        }

        var byKey = new Dictionary<ProcessKey, ProcessNode>(current.Processes.Count);
        var nodes = new List<ProcessNode>(current.Processes.Count);
        var indexByPid = new Dictionary<int, int>(current.Processes.Count);
        foreach (var sample in current.Processes)
        {
            var node = new ProcessNode(sample, Measure(sample, before.GetValueOrDefault(sample.Key), elapsed));
            if (byKey.TryAdd(sample.Key, node))
            {
                indexByPid[sample.Key.Pid] = nodes.Count;
                nodes.Add(node);
            }
        }

        var parents = FindParents(nodes, indexByPid);
        BreakCycles(parents);

        var roots = new List<ProcessNode>();
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (parents[i] >= 0)
            {
                nodes[parents[i]].Attach(node);
                continue;
            }

            node.ParentState = node.Sample.ParentPid == 0 ? ParentState.None : ParentState.Exited;
            roots.Add(node);
        }

        Accumulate(roots, nodes.Count);
        return new ProcessTree(roots, byKey) { CpuPercent = MeasureAll(previous?.IdleTime, current.IdleTime, elapsed) };
    }

    private static int[] FindParents(List<ProcessNode> nodes, Dictionary<int, int> indexByPid)
    {
        var parents = new int[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            var child = nodes[i].Sample;
            var real = child.ParentPid != 0
                && indexByPid.TryGetValue(child.ParentPid, out var p)
                && p != i
                && (child.ParentPid == SystemPid || nodes[p].Key.CreateTime <= child.Key.CreateTime);
            parents[i] = real ? indexByPid[child.ParentPid] : -1;
        }

        return parents;
    }

    // При равном времени создания или через System ссылки могут замкнуться
    private static void BreakCycles(int[] parents)
    {
        var walk = new int[parents.Length];
        for (var start = 0; start < parents.Length; start++)
        {
            var current = start;
            var last = -1;
            while (current >= 0 && walk[current] == 0)
            {
                walk[current] = start + 1;
                last = current;
                current = parents[current];
            }

            if (current >= 0 && last >= 0 && walk[current] == start + 1)
                parents[last] = -1;
        }
    }

    // Без рекурсии: цепочка потомков может быть очень длинной
    private static void Accumulate(List<ProcessNode> roots, int count)
    {
        var order = new List<ProcessNode>(count);
        order.AddRange(roots);
        for (var i = 0; i < order.Count; i++)
            order.AddRange(order[i].Children);

        for (var i = order.Count - 1; i >= 0; i--)
        {
            var node = order[i];
            if (node.Parent is { } parent)
            {
                parent.Subtree += node.Subtree;
                parent.SubtreeCount += node.SubtreeCount;
            }
        }
    }

    private double? MeasureAll(long? idleBefore, long? idleNow, TimeSpan elapsed) =>
        elapsed > TimeSpan.Zero && idleNow - idleBefore is { } idle
            ? Math.Clamp(100 - (idle / ((double)elapsed.Ticks * _logicalProcessorCount) * 100), 0, 100)
            : null;

    private ProcessMetrics Measure(ProcessSample now, ProcessSample? before, TimeSpan elapsed)
    {
        if (before is null)
            return new ProcessMetrics(0, 0, now.PrivateBytes, now.WorkingSetBytes, HasRates: false);

        // TimeSpan.Ticks и время процессора измеряются в одних единицах по 100 нс
        var cpuDelta = (double)(now.KernelTime + now.UserTime) - (before.KernelTime + before.UserTime);
        var cpu = Math.Clamp(cpuDelta / ((double)elapsed.Ticks * _logicalProcessorCount) * 100, 0, 100);
        var ioDelta = (double)(now.ReadBytes + now.WriteBytes) - (before.ReadBytes + before.WriteBytes);
        var io = Math.Max(0, ioDelta / elapsed.TotalSeconds);

        return new ProcessMetrics(cpu, io, now.PrivateBytes, now.WorkingSetBytes, HasRates: true);
    }
}
