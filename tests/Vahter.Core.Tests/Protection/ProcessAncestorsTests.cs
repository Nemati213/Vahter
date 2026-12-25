using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Tests.Protection;

public sealed class ProcessAncestorsTests
{
    private static readonly ProcessKey Self = new(50, 500);

    [Fact]
    public void Parents_are_found_up_to_explorer()
    {
        Assert.Equal(
            [new ProcessKey(40, 400), new ProcessKey(30, 300)],
            Find(
                Sample(10, 100, 9, "terminal.exe"),
                Sample(20, 200, 10, "Explorer.EXE"),
                Sample(30, 300, 20, "WindowsTerminal.exe"),
                Sample(40, 400, 30, "powershell.exe"),
                Sample(41, 410, 40, "brother.exe"),
                Sample(50, 500, 40, "Vahter.App.exe")));
    }

    [Theory]
    [InlineData("svchost.exe", 1)]
    [InlineData("scheduler.exe", 0)]
    public void Services_are_not_ancestors(string name, int session) =>
        Assert.Empty(Find(Sample(40, 400, 4, name, session), Sample(50, 500, 40, "Vahter.App.exe")));

    [Fact]
    public void Newer_owner_of_the_parent_pid_is_a_stranger() =>
        Assert.Equal(
            [new ProcessKey(40, 400)],
            Find(
                Sample(30, 450, 1, "stranger.exe"),
                Sample(40, 400, 30, "cmd.exe"),
                Sample(50, 500, 40, "Vahter.App.exe")));

    [Fact]
    public void Missing_process_or_a_loop_does_not_hang()
    {
        Assert.Empty(Find(Sample(40, 400, 30, "cmd.exe")));
        Assert.Equal(
            [new ProcessKey(40, 500)],
            Find(Sample(40, 500, 50, "cmd.exe"), Sample(50, 500, 40, "Vahter.App.exe")));
    }

    private static IReadOnlyList<ProcessKey> Find(params ProcessSample[] processes) =>
        ProcessAncestors.Find(new ProcessSnapshot(DateTime.UtcNow, 1, processes), Self);

    private static ProcessSample Sample(int pid, long createTime, int parentPid, string name, int session = 1) => new()
    {
        Key = new ProcessKey(pid, createTime),
        ParentPid = parentPid,
        ImageName = name,
        SessionId = session,
    };
}
