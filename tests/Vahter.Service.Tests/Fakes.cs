using System.Threading.Channels;
using Vahter.Core.History;
using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Tests.Shared;

namespace Vahter.Service.Tests;

internal sealed class FakeSnapshots(TimeProvider time) : IProcessSnapshotSource
{
    private int _captured;

    public volatile IReadOnlyList<ProcessSample> Processes = [];

    /// <summary>Сколько снимков уже взяли.</summary>
    public int Captured => Volatile.Read(ref _captured);

    public ProcessSnapshot Capture()
    {
        var snapshot = new ProcessSnapshot(time.GetUtcNow().UtcDateTime, time.GetTimestamp(), Processes);
        Interlocked.Increment(ref _captured);
        return snapshot;
    }
}

/// <summary>События, которые рассказывает тест.</summary>
internal sealed class FakeEvents : IProcessEventSource
{
    private readonly Channel<ProcessEvent> _events = Channel.CreateUnbounded<ProcessEvent>();
    private int _taken;
    private int _told;

    public ProcessEventOrigin Origin => ProcessEventOrigin.Etw;

    public long LostEvents { get; set; }

    public void Tell(ProcessEvent processEvent)
    {
        _told++;
        Assert.True(_events.Writer.TryWrite(processEvent));
    }

    /// <summary>Так кончается чтение, когда сеанс событий остановил кто-то другой.</summary>
    public void Break() => _events.Writer.Complete(new IOException("Сеанс остановлен"));

    /// <summary>Ждёт, пока служба разберёт всё рассказанное.</summary>
    public void WaitUntilHeard() =>
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _taken) == _told, TimeSpan.FromSeconds(30)));

    public async IAsyncEnumerable<ProcessEvent> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var processEvent in _events.Reader.ReadAllAsync(cancellationToken))
        {
            yield return processEvent;
            Interlocked.Increment(ref _taken);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeSleep : ISleepLog
{
    /// <summary>null: журнал не читается.</summary>
    public volatile IReadOnlyList<TimeRange>? Ranges = [];

    public IReadOnlyList<TimeRange>? Read(DateTime sinceUtc) =>
        Ranges is { } ranges ? [.. ranges.Where(x => x.ToUtc > sinceUtc)] : null;
}

internal sealed class FakeMemory : IMemoryStatusSource
{
    public const long Gigabyte = 1L << 30;

    public long Free { get; set; } = 8 * Gigabyte;

    public MemoryStatus Read() => new(16 * Gigabyte, Free, 10 * Gigabyte, 32 * Gigabyte);
}

internal static class Samples
{
    public static readonly DateTime Start = new SteppedTime().Now;

    public static ProcessKey Key(int pid) => new(pid, Start.AddHours(-1).AddSeconds(pid).ToFileTimeUtc());

    public static string PathOf(int pid) => $@"C:\Apps\{pid}\app{pid}.exe";

    public static ProcessSample Process(int pid, double cpuMs = 0, long memoryMB = 10, long read = 0, int parent = 0) => new()
    {
        Key = Key(pid),
        ParentPid = parent,
        ImageName = $"app{pid}.exe",
        SessionId = 1,
        UserTime = TimeSpan.FromMilliseconds(cpuMs).Ticks,
        PrivateBytes = memoryMB << 20,
        WorkingSetBytes = memoryMB << 19,
        ReadBytes = read,
    };

    public static ProcessStarted Started(int pid, DateTime at) => new(at, Key(pid), 0, 1, $"app{pid}.exe", PathOf(pid));
}
