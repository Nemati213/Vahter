using Vahter.Core.Processes;

namespace Vahter.Core.Tests;

public sealed class ProcessKeyTests
{
    [Fact]
    public void Reused_pid_is_a_different_process()
    {
        var first = new ProcessKey(4242, 133_000_000_000_000_000);
        var second = first with { CreateTime = first.CreateTime + 1 };

        Assert.NotEqual(first, second);
        Assert.Equal(2, new HashSet<ProcessKey> { first, second }.Count);
    }

    [Fact]
    public void Creation_time_is_read_as_utc_filetime()
    {
        var started = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        var key = new ProcessKey(1, started.ToFileTimeUtc());

        Assert.Equal(started, key.StartedAtUtc);
        Assert.Equal(DateTimeKind.Utc, key.StartedAtUtc.Kind);
    }
}
