using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Journal;
using Vahter.Core.Protection;

namespace Vahter.Storage.Tests;

public sealed class OpeningTests : StoreFixture
{
    private static readonly TimeRange Day = new(Noon, Noon.AddDays(1));

    [Fact]
    public void New_file_gets_its_settings()
    {
        Assert.Equal(HistoryState.Ready, Store.State);
        Assert.Equal(1, Query("PRAGMA user_version"));
        Assert.Equal(1, Query("SELECT journal_mode = 'wal' FROM pragma_journal_mode"));
        Assert.True(Store.Reader.SizeBytes > 0);
    }

    [Fact]
    public async Task What_was_in_memory_is_written_on_exit()
    {
        Store.Writer.Enqueue(Batch(Noon, Load(1)));
        await ReopenAsync();

        Assert.Equal(HistoryState.Ready, Store.State);
        Assert.Single((await Store.Reader.GetTopAsync(Day, LoadKind.Cpu, 10, Cancel)).Rows);
    }

    [Fact]
    public async Task File_of_a_newer_version_is_left_alone()
    {
        await Store.DisposeAsync();
        using (var connection = Connect())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version = 99; PRAGMA wal_checkpoint(TRUNCATE)";
            command.ExecuteNonQuery();
        }

        var before = File.ReadAllBytes(Path);
        await ReopenAsync();

        Assert.Equal(HistoryState.CreatedByNewerVersion, Store.State);
        Store.Writer.Enqueue(Batch(Noon, Load(1)));
        await Store.Writer.RecordGapAsync(new HistoryGap(Day, GapReason.Away), Cancel);
        Assert.True(Store.Flush());
        await Assert.ThrowsAsync<IOException>(() => Store.Reader.GetTopAsync(Day, LoadKind.Cpu, 10, Cancel));
        await Assert.ThrowsAsync<IOException>(() => Store.Usage.GetProgressAsync(Cancel));
        await Assert.ThrowsAsync<IOException>(() => Store.Usage.AddAsync([], new UsageProgress(null, null), Cancel));

        await Store.DisposeAsync();
        Assert.Equal(before, File.ReadAllBytes(Path));
    }

    [Fact]
    public async Task Broken_file_is_set_aside_and_history_starts_anew()
    {
        await Store.DisposeAsync();
        var garbage = new string('я', 5000);
        File.WriteAllText(Path, garbage);
        File.WriteAllText(Path + "-wal", "чужой журнал");
        await ReopenAsync();

        Assert.Equal(HistoryState.Ready, Store.State);
        Assert.Equal(garbage, File.ReadAllText(Path + ".bad"));
        Store.Writer.Enqueue(Batch(Noon, Load(1)));
        Assert.True(Store.Flush());
    }

    [Fact]
    public async Task Impossible_path_is_a_state_and_not_an_exception()
    {
        await using var store = HistoryStore.Open(System.IO.Path.Combine(Path, "history.db"), TimeProvider.System);

        Assert.Equal(HistoryState.Unavailable, store.State);
        Assert.Equal(0, store.Reader.SizeBytes);
        await store.Writer.RecordActionAsync(
            new JournalEntry
            {
                AtUtc = Noon,
                Action = ProcessAction.Kill,
                Target = Key(1),
                Initiator = ActionInitiator.User,
                Result = ActionResult.Done,
            },
            Cancel);
    }
}
