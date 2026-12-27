using Vahter.Core.Processes;
using Vahter.Core.Suspension;

namespace Vahter.Core.Tests.Suspension;

public sealed class FreezeStateTests
{
    private static readonly DateTime Noon = new(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(9, 9, 60, FreezeState.Frozen)]
    [InlineData(9, 10, 60, FreezeState.Partly)]
    [InlineData(0, 9, 60, FreezeState.ResumedOutside)]
    // Снимок снят до заморозки или между записью и самой заморозкой
    [InlineData(0, 9, -1, FreezeState.Frozen)]
    [InlineData(0, 9, 1, FreezeState.Frozen)]
    public void Record_is_checked_against_the_snapshot(int suspended, int threads, int secondsAfter, FreezeState expected)
    {
        var record = new SuspendedProcess(new ProcessKey(1, 100), "app.exe", 1, Noon);
        var sample = new ProcessSample
        {
            Key = record.Key,
            ParentPid = 0,
            ImageName = "app.exe",
            ThreadCount = threads,
            SuspendedThreadCount = suspended,
            IsSuspended = suspended == threads,
        };

        Assert.Equal(expected, record.Judge(sample, Noon.AddSeconds(secondsAfter)));
    }
}
