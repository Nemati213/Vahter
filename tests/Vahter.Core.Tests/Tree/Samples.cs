using Vahter.Core.Processes;
using Vahter.Core.Tree;

namespace Vahter.Core.Tests.Tree;

internal static class Samples
{
    public static ProcessSample Process(int pid, int parent, long created, string name = "a.exe", long cpu = 0, long bytes = 0) => new()
    {
        Key = new ProcessKey(pid, created),
        ParentPid = parent,
        ImageName = name,
        UserTime = cpu,
        PrivateBytes = bytes,
        WorkingSetBytes = bytes,
    };

    public static ProcessSnapshot Snapshot(double seconds, params ProcessSample[] processes) =>
        new(DateTime.UnixEpoch, TimeSpan.FromSeconds(seconds).Ticks, processes);

    public static ProcessTreeBuilder Builder(int cores = 1) => new(new TickTime(), cores);

    public static ProcessNode Node(this ProcessTree tree, int pid) => tree.All.Single(n => n.Key.Pid == pid);

    private sealed class TickTime : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
