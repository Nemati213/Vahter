using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Tests.Monitoring;

namespace Vahter.Storage.Tests;

public sealed class WriterTests : StoreFixture
{
    private static readonly TimeRange Hour = new(Noon, Noon.AddHours(1));

    [Fact]
    public async Task Samples_wait_for_their_minute()
    {
        var time = new FakeTime();
        var path = Path + "2";
        await using var store = HistoryStore.Open(path, time, new HistoryOptions());
        await time.WhenAsleep().WaitAsync(TimeSpan.FromSeconds(10), Cancel);
        store.Writer.Enqueue(Batch(DateTime.UnixEpoch, Load(1)));
        var range = new TimeRange(DateTime.UnixEpoch, DateTime.UnixEpoch.AddHours(1));
        Assert.Empty((await store.Reader.GetTopAsync(range, LoadKind.Cpu, 10, Cancel)).Rows);

        time.AdvanceToNextTimer();
        await time.WhenAsleep().WaitAsync(TimeSpan.FromSeconds(10), Cancel);

        Assert.Equal(DateTimeOffset.UnixEpoch.AddMinutes(1), time.GetUtcNow());
        Assert.Single((await store.Reader.GetTopAsync(range, LoadKind.Cpu, 10, Cancel)).Rows);
    }

    [Fact]
    public async Task Actions_are_written_at_once_and_come_back_whole()
    {
        var full = Entry(1) with
        {
            AtUtc = Noon.AddTicks(1_234_567),
            Action = ProcessAction.SetPriority,
            TargetName = "Проводник.exe",
            TargetPath = @"D:\Папка 'в кавычках'\Проводник.exe",
            Initiator = ActionInitiator.Rule("Ночью тише"),
            Result = new ActionResult(ActionOutcome.Failed, RefusalReason.Impostor, int.MinValue),
            Argument = "Idle",
        };
        await Store.Writer.RecordActionAsync(full, Cancel);
        await Store.Writer.RecordActionAsync(Entry(2) with { AtUtc = Noon.AddMinutes(1) }, Cancel);
        await Store.Writer.RecordActionAsync(Entry(3) with { AtUtc = Noon.AddMinutes(1) }, Cancel);
        await Store.Writer.RecordActionAsync(Entry(4) with { AtUtc = Hour.ToUtc }, Cancel);

        var entries = await Store.Reader.GetActionsAsync(Hour, 10, Cancel);

        Assert.Equal([3, 2, 1], entries.Select(x => x.Target.Pid));
        Assert.Equal(full, entries[2]);
        Assert.Equal(3, Assert.Single(await Store.Reader.GetActionsAsync(Hour, 1, Cancel)).Target.Pid);
    }

    [Fact]
    public async Task Memory_events_come_back_whole()
    {
        var first = new MemoryEvent(Noon, 1, 2, 3, []);
        var second = new MemoryEvent(Noon.AddTicks(1), long.MaxValue, 5, 6, [new("Игра.exe", 7), new("b.exe", 8)]);
        await Store.Writer.RecordMemoryEventAsync(first, Cancel);
        await Store.Writer.RecordMemoryEventAsync(second, Cancel);

        Assert.Equivalent(new[] { second, first }, await Store.Reader.GetMemoryEventsAsync(Hour, 10, Cancel), strict: true);
    }

    [Fact]
    public async Task Unusable_records_fail_at_once_and_do_not_clog_the_queue()
    {
        var local = new TimeRange(DateTime.SpecifyKind(Noon, DateTimeKind.Local), Noon.AddHours(1));
        Assert.Throws<ArgumentException>(() => Store.Writer.Enqueue(new LoadBatch(local, [])));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.Writer.RecordGapAsync(new HistoryGap(local, GapReason.Away), Cancel));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Store.Writer.RecordActionAsync(Entry(1) with { AtUtc = default }, Cancel));

        await Store.Writer.RecordActionAsync(Entry(2), Cancel);
        Assert.Single(await Store.Reader.GetActionsAsync(Hour, 10, Cancel));
    }

    [Fact]
    public async Task Busy_file_delays_writing_and_loses_nothing()
    {
        using (var other = Connect())
        using (other.BeginTransaction())
        {
            Store.Writer.Enqueue(Batch(Noon, Load(1)));
            await Store.Writer.RecordActionAsync(Entry(1), Cancel);
            Assert.False(Store.Flush());
        }

        Store.Writer.Enqueue(Batch(Noon.AddSeconds(5), Load(1)));
        Assert.True(Store.Flush());

        Assert.Single(await Store.Reader.GetActionsAsync(Hour, 10, Cancel));
        var top = await Store.Reader.GetTopAsync(Hour, LoadKind.Cpu, 10, Cancel);
        Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(top.Rows).CpuTime);
        Assert.Empty(top.Gaps);
    }

    [Fact]
    public async Task What_did_not_fit_into_memory_becomes_a_gap()
    {
        Options = Options with { MaxPendingBatches = 3, MaxPendingRecords = 2 };
        await ReopenAsync();
        using (var other = Connect())
        using (other.BeginTransaction())
        {
            Work(Noon, TimeSpan.FromMinutes(1), Load(1));
            for (var pid = 1; pid <= 2; pid++)
                await Store.Writer.RecordActionAsync(Entry(pid), Cancel);
            Store.Writer.Enqueue(Batch(Noon.AddMinutes(1), Load(1)));
        }

        Assert.True(Store.Flush());

        var history = await Store.Reader.GetProcessAsync(Key(1), Hour, 1000, Cancel);
        Assert.Equal([Noon.AddSeconds(50), Noon.AddSeconds(55), Noon.AddSeconds(60)], history.Points.Select(x => x.FromUtc));
        Assert.Contains(new HistoryGap(new TimeRange(Noon, Noon.AddSeconds(50)), GapReason.WriteFailed), history.Gaps);
        Assert.Equal([2, 1], (await Store.Reader.GetActionsAsync(Hour, 10, Cancel)).Select(x => x.Target.Pid));
    }

    [Fact]
    public void Exit_is_kept_only_for_processes_in_history()
    {
        Store.Writer.Enqueue(new ProcessExited(Noon, Key(1), 5));
        Store.Writer.Enqueue(new ProcessExited(Noon, Key(2), null));
        Assert.True(Store.Flush());

        // Последний замер пришёл позже выхода
        Store.Writer.Enqueue(Batch(Noon, Load(1), Load(3)));
        Assert.True(Store.Flush());

        Assert.Equal(2, Query("SELECT count(*) FROM process"));
        Assert.Equal(1, Query($"SELECT pid FROM process WHERE exited = {Noon.ToFileTimeUtc()} AND exit_code = 5"));
        Assert.Equal(1, Query("SELECT count(*) FROM process WHERE exited IS NULL"));
    }

    [Fact]
    public void Process_keeps_what_was_once_known_about_it()
    {
        var parent = new ProcessKey(9, 1);
        Store.Writer.Enqueue(Batch(Noon, Load(1) with { Parent = parent }));
        Assert.True(Store.Flush());
        Store.Writer.Enqueue(Batch(Noon.AddSeconds(5), Load(1) with { ImagePath = null }));
        Assert.True(Store.Flush());

        Assert.Equal(1, Query(@"SELECT count(*) FROM process WHERE parent_pid = 9 AND parent_created = 1 AND path = 'C:\Apps\p1.exe'"));
    }

    [Fact]
    public async Task Records_from_many_threads_are_all_kept()
    {
        await Task.WhenAll(Enumerable.Range(1, 50).Select(pid => Task.Run(
            async () =>
            {
                Store.Writer.Enqueue(Batch(Noon.AddSeconds(pid * 5), Load(pid)));
                await Store.Writer.RecordActionAsync(Entry(pid), Cancel);
                Store.Flush();
            },
            Cancel)));

        Assert.Equal(50, (await Store.Reader.GetActionsAsync(Hour, 100, Cancel)).Select(x => x.Target.Pid).Distinct().Count());
        Assert.Equal(50, (await Store.Reader.GetTopAsync(Hour, LoadKind.Cpu, 100, Cancel)).Rows.Count);
    }

    private static JournalEntry Entry(int pid) => new()
    {
        AtUtc = Noon,
        Action = ProcessAction.Kill,
        Target = Key(pid),
        Initiator = ActionInitiator.User,
        Result = ActionResult.Done,
    };
}
