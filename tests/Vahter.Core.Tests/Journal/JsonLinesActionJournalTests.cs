using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Tests.Journal;

public sealed class JsonLinesActionJournalTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _path;
    private readonly JsonLinesActionJournal _journal;

    public JsonLinesActionJournalTests()
    {
        _path = _folder.PathTo("actions.jsonl");
        _journal = new JsonLinesActionJournal(_path, TimeProvider.System);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Entries_come_back_whole_and_newest_first()
    {
        var full = Entry(1) with
        {
            Action = ProcessAction.SetPriority,
            TargetName = "Проводник.exe",
            TargetPath = @"D:\Папка\Проводник.exe",
            Initiator = ActionInitiator.Rule("Ночью тише"),
            Result = ActionResult.Refused(RefusalReason.Impostor),
            Argument = "Idle",
        };
        _journal.Write(full);
        _journal.Write(Entry(2));

        var entries = _journal.ReadRecent(10);
        Assert.Equal(2, entries.Count);
        Assert.Equal(Entry(2), entries[0]);
        Assert.Equal(full, entries[1]);
        Assert.Equal(Entry(2), Assert.Single(_journal.ReadRecent(1)));

        var text = File.ReadAllText(_path);
        Assert.Contains("Ночью тише", text, StringComparison.Ordinal);
        Assert.Contains("\"Impostor\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Broken_and_torn_lines_do_not_spoil_the_rest()
    {
        _journal.Write(Entry(1));
        File.AppendAllText(_path, "мусор\n{}\nnull\n{\"at\":\"2026-01-0");
        _journal.Write(Entry(2));

        Assert.Equal("2 1", Pids());
    }

    [Fact]
    public void Full_file_becomes_the_only_old_one()
    {
        for (var i = 1; i <= 3; i++)
        {
            _journal.Write(Entry(i));
            if (i < 3)
                File.AppendAllText(_path, new string('x', (int)JsonLinesActionJournal.MaxFileBytes));
        }

        Assert.Equal("3 2", Pids());
        Assert.True(new FileInfo(_path).Length < 1000);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(_path)!).Length);
    }

    [Fact]
    public void Disk_trouble_is_not_thrown()
    {
        var file = _folder.PathTo("file");
        File.WriteAllText(file, "x");
        var journal = new JsonLinesActionJournal(Path.Combine(file, "actions.jsonl"), TimeProvider.System);

        journal.Write(Entry(1));

        Assert.Empty(journal.ReadRecent(10));
    }

    [Fact]
    public void Parallel_writes_are_all_kept()
    {
        Parallel.For(1, 101, i => _journal.Write(Entry(i)));

        Assert.Equal(100, _journal.ReadRecent(1000).Select(x => x.Target.Pid).Distinct().Count());
    }

    private static JournalEntry Entry(int pid) => new()
    {
        AtUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        Action = ProcessAction.Kill,
        Target = new ProcessKey(pid, 100),
        Initiator = ActionInitiator.User,
        Result = ActionResult.Done,
    };

    private string Pids() => string.Join(' ', _journal.ReadRecent(10).Select(x => x.Target.Pid));
}
