namespace Vahter.Native.Tests;

public sealed class SystemInfoTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Memory_is_reported_in_bytes()
    {
        var status = new SystemMemoryStatusSource().Read();

        Assert.InRange(status.TotalPhysical, 2 * GB, 4096 * GB);
        Assert.InRange(status.AvailablePhysical, 1, status.TotalPhysical);
        Assert.True(status.CommitLimit >= status.TotalPhysical);
        Assert.InRange(status.CommitTotal, 1, status.CommitLimit);
    }

    [Fact]
    public void Processor_count_covers_whole_machine()
    {
        Assert.True(ProcessorInfo.LogicalProcessorCount >= Environment.ProcessorCount);
    }
}
