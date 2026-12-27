using System.Diagnostics;

namespace Vahter.Native.Tests;

public sealed class NtProcessSnapshotSourceTests : IDisposable
{
    private const long MB = 1024 * 1024;

    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);

    public void Dispose() => _source.Dispose();

    [Fact]
    public void Own_process_is_present_with_real_numbers()
    {
        var before = Stopwatch.GetTimestamp();
        var snapshot = _source.Capture();

        var own = Assert.Single(snapshot.Processes, p => p.Key.Pid == Environment.ProcessId);
        Assert.Equal(CurrentProcessKey.Get(), own.Key);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), own.ImageName, ignoreCase: true);

        using var self = Process.GetCurrentProcess();
        Assert.Equal(self.StartTime.ToFileTimeUtc(), own.Key.CreateTime);
        Assert.Equal(self.SessionId, own.SessionId);
        Assert.InRange(own.PrivateBytes, 4 * MB, 4096 * MB);
        Assert.InRange(own.WorkingSetBytes, 4 * MB, 4096 * MB);
        Assert.InRange(own.PrivateBytes, self.PrivateMemorySize64 / 2, self.PrivateMemorySize64 * 2);
        Assert.True(own.UserTime + own.KernelTime > 0);
        Assert.True(own.ReadBytes > 0);
        Assert.True(own.ThreadCount > 0);
        Assert.True(own.HandleCount > 0);
        Assert.False(own.IsSuspended);
        Assert.True(snapshot.Timestamp >= before);
        Assert.Equal(DateTimeKind.Utc, snapshot.CapturedAtUtc.Kind);
    }

    [Fact]
    public void Idle_process_is_skipped_and_system_has_a_name()
    {
        var processes = _source.Capture().Processes;

        Assert.DoesNotContain(processes, p => p.Key.Pid <= 0);
        Assert.Equal("System", Assert.Single(processes, p => p.Key.Pid == 4).ImageName);
        Assert.Equal(processes.Count, processes.Select(p => p.Key).Distinct().Count());
    }

    [Fact]
    public void Idle_time_grows_no_faster_than_all_the_cores_together()
    {
        var first = _source.Capture();
        Thread.Sleep(500);
        var second = _source.Capture();

        var elapsed = Stopwatch.GetElapsedTime(first.Timestamp, second.Timestamp).Ticks;
        Assert.InRange(second.IdleTime!.Value - first.IdleTime!.Value, 0, (long)(elapsed * 1.1) * ProcessorInfo.LogicalProcessorCount);
    }

    [Fact]
    public void Many_snapshots_do_not_grow_managed_memory()
    {
        var count = _source.Capture().Processes.Count;
        _source.Capture();

        var retained = GC.GetTotalMemory(forceFullCollection: true);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 50; i++)
            _source.Capture();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        retained = GC.GetTotalMemory(forceFullCollection: true) - retained;

        // Сам буфер почти мегабайт. Окажись он в куче, на снимок ушло бы намного больше
        Assert.True(allocated / 50 < (count * 400L) + (64 * 1024), $"На снимок выделено {allocated / 50} байт");
        Assert.True(retained < 2 * MB, $"Осталось лишних {retained} байт");
    }

    [Fact]
    public void Names_are_reused_between_snapshots()
    {
        var first = _source.Capture().Processes.Single(p => p.Key == CurrentProcessKey.Get());
        var second = _source.Capture().Processes.Single(p => p.Key == CurrentProcessKey.Get());

        Assert.Same(first.ImageName, second.ImageName);
    }

    [Fact]
    public void Children_have_correct_parent()
    {
        using var target = TestTargetProcess.Start("--children", "2");

        var processes = _source.Capture().Processes;

        Assert.Equal(Environment.ProcessId, processes.Single(p => p.Key == target.Key).ParentPid);
        Assert.Equal(2, target.Descendants.Count);
        Assert.All(target.Descendants, key => Assert.Equal(target.Pid, processes.Single(p => p.Key == key).ParentPid));
    }

    [Fact]
    public void Exited_process_is_gone_even_while_its_handle_is_open()
    {
        using var target = TestTargetProcess.Start("--lifetime", "1");

        // Подопытный держит свой дескриптор открытым до Dispose
        Assert.True(target.WaitForExit(TimeSpan.FromSeconds(30)));

        Assert.DoesNotContain(_source.Capture().Processes, p => p.Key == target.Key);
    }

    [Fact]
    public void Failed_growth_does_not_break_the_next_snapshot()
    {
        const uint TooSmall = 4096;
        var noMemory = false;
        using var source = new NtProcessSnapshotSource(
            TimeProvider.System, TooSmall,
            size => noMemory && size > TooSmall ? throw new InsufficientMemoryException() : new NativeBuffer(size));

        noMemory = true;
        Assert.Throws<InsufficientMemoryException>(() => source.Capture());
        Assert.Throws<InsufficientMemoryException>(() => source.Capture());

        noMemory = false;
        Assert.Contains(source.Capture().Processes, p => p.Key == CurrentProcessKey.Get());
    }

    [Fact]
    public void Idle_source_takes_no_memory()
    {
        var sizes = new List<uint>();
        using var source = new NtProcessSnapshotSource(TimeProvider.System, 4 * 1024 * 1024, size =>
        {
            sizes.Add(size);
            return new NativeBuffer(size);
        });
        Assert.Empty(sizes);

        source.Capture();
        source.Capture();

        Assert.Single(sizes);
    }

    [Fact]
    public unsafe void Freed_buffer_gives_no_pointer()
    {
        var buffer = new NativeBuffer(16);
        Assert.True(buffer.Pointer != null);

        buffer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => (nint)buffer.Pointer);
    }

    [Fact]
    public void Capture_after_dispose_is_an_error_not_a_crash()
    {
        _source.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _source.Capture());
    }
}
