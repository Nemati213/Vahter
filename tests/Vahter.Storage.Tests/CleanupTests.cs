using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Journal;
using Vahter.Core.Protection;

namespace Vahter.Storage.Tests;

public sealed class CleanupTests : StoreFixture
{
    [Fact]
    public async Task Old_samples_stay_only_in_the_rough_tables()
    {
        Clock.Now = Noon;
        Work(Noon, TimeSpan.FromMinutes(1), Load(1, cpu: 7));
        Assert.True(Store.Flush());

        Clock.Now = Noon.AddDays(2);
        Store.Writer.Enqueue(Batch(Clock.Now, Load(2)));
        Assert.True(Store.Flush());
        Assert.Equal((1, 2, 2), Counts());

        // Подробного уже нет, но час двухдневной давности всё равно виден, только крупнее
        var hour = new TimeRange(Noon, Noon.AddHours(1));
        var history = await Store.Reader.GetProcessAsync(Key(1), hour, 2000, Cancel);
        Assert.Equal(TimeSpan.FromMinutes(1), history.Step);
        Assert.Equal(7, Assert.Single(history.Points).CpuPercent, 3);

        Clock.Now = Noon.AddDays(10);
        Assert.True(Store.Flush());
        Assert.Equal((0, 0, 2), Counts());
        Assert.InRange(Assert.Single((await Store.Reader.GetProcessAsync(Key(1), hour, 2000, Cancel)).Points).CpuPercent, 0.1, 1);
    }

    [Fact]
    public async Task After_half_a_year_nothing_is_left()
    {
        Clock.Now = Noon;
        Store.Writer.Enqueue(Batch(Noon, Load(1)));
        await Store.Writer.RecordMemoryEventAsync(new MemoryEvent(Noon, 1, 2, 3, []), Cancel);
        await Store.Writer.RecordGapAsync(new HistoryGap(new TimeRange(Noon, Noon.AddHours(1)), GapReason.Away), Cancel);
        await Store.Writer.RecordActionAsync(
            new JournalEntry
            {
                AtUtc = Noon,
                Action = ProcessAction.Kill,
                Target = Key(1),
                Initiator = ActionInitiator.User,
                Result = ActionResult.Done,
            },
            Cancel);
        await Store.Usage.AddAsync(
            [new UsageQuarter(Noon, [new ProgramTime(new UsageProgram("a", "a", "a"), TimeSpan.FromMinutes(1), default)], default, default, default)],
            new UsageProgress(Noon, null),
            Cancel);
        Assert.True(Store.Flush());

        Clock.Now = Noon.AddDays(181);
        Assert.True(Store.Flush());

        foreach (var table in new[] { "process", "sample_5s", "sample_1m", "sample_1h", "action", "memory_event", "gap", "program", "usage_15m", "coverage_15m" })
            Assert.Equal(0, Query($"SELECT count(*) FROM {table}"));

        // Докуда досчитано, забывать нельзя: время посчиталось бы заново
        Assert.Equal(Noon, (await Store.Usage.GetProgressAsync(Cancel)).RunUntilUtc);
    }

    [Fact]
    public async Task File_never_outgrows_the_limit_and_the_oldest_goes_first()
    {
        const int Limit = 1024 * 1024;
        Options = Options with { MaxFileBytes = Limit };
        await ReopenAsync();
        var action = new JournalEntry
        {
            AtUtc = Noon,
            Action = ProcessAction.Kill,
            Target = Key(1),
            Initiator = ActionInitiator.User,
            Result = ActionResult.Done,
        };
        await Store.Writer.RecordActionAsync(action, Cancel);

        var items = Enumerable.Range(1, 50).Select(pid => Load(pid)).ToList();
        var end = Noon;
        for (var i = 0; i < 80; i++)
        {
            Work(end, TimeSpan.FromMinutes(1), items);
            end = end.AddMinutes(1);
            Clock.Now = end;
            Assert.True(Store.Flush());
            Assert.InRange(new FileInfo(Path).Length, 0, Limit);
        }

        var last = new TimeRange(end.AddMinutes(-1), end);
        Assert.Equal(50, (await Store.Reader.GetTopAsync(last, LoadKind.Cpu, 100, Cancel)).Rows.Count);
        Assert.True(Query("SELECT min(t) FROM sample_5s") > new DateTimeOffset(Noon).ToUnixTimeSeconds());
        Assert.Single(await Store.Reader.GetActionsAsync(new TimeRange(Noon, end), 10, Cancel));
    }

    [Fact]
    public async Task Batch_that_did_not_fit_gets_in_after_some_room_is_made()
    {
        Options = Options with { MaxFileBytes = 1024 * 1024 };
        await ReopenAsync();
        var items = Enumerable.Range(1, 100).Select(pid => Load(pid)).ToList();
        var end = Noon;
        var refused = 0;
        for (var i = 0; i < 15; i++)
        {
            // Больше пятой части предела за раз: заранее столько не освобождают
            Work(end, TimeSpan.FromMinutes(10), items);
            end = end.AddMinutes(10);
            Clock.Now = end;
            for (var attempt = 0; !Store.Flush(); attempt++)
            {
                refused++;
                Assert.True(attempt < 20, "Место так и не освободилось");
            }
        }

        Assert.True(refused > 0);
        var last = new TimeRange(end.AddMinutes(-10), end);
        var top = await Store.Reader.GetTopAsync(last, LoadKind.Cpu, 100, Cancel);
        Assert.Equal(100, top.Rows.Count);
        Assert.All(top.Rows, row => Assert.Equal(TimeSpan.FromMinutes(1), row.CpuTime));
        Assert.Empty(top.Gaps);
    }

    private (long Seconds, long Minutes, long Hours) Counts() => (
        Query("SELECT count(DISTINCT p) FROM sample_5s"),
        Query("SELECT count(DISTINCT p) FROM sample_1m"),
        Query("SELECT count(DISTINCT p) FROM sample_1h"));
}
