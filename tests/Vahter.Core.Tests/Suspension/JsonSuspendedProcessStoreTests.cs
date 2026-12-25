using Vahter.Core.Processes;
using Vahter.Core.Suspension;
using Vahter.Core.Tests.Journal;

namespace Vahter.Core.Tests.Suspension;

public sealed class JsonSuspendedProcessStoreTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempFolder _folder = new();
    private readonly string _path;

    public JsonSuspendedProcessStoreTests() => _path = _folder.PathTo("suspended.json");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void List_survives_a_restart()
    {
        var store = new JsonSuspendedProcessStore(_path);
        Assert.True(store.TrySet(Frozen(1)));
        Assert.True(store.TrySet(Frozen(2)));
        Assert.True(store.TrySet(Frozen(2) with { Count = 3 }));
        store.Remove(Frozen(1).Key);

        var reopened = new JsonSuspendedProcessStore(_path);

        Assert.Equal(Frozen(2) with { Count = 3 }, Assert.Single(reopened.GetAll()));
        Assert.Null(reopened.Find(new ProcessKey(2, 999)));
        Assert.Equal(_path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[{\"pid\":1,")]
    public void Broken_file_is_set_aside(string content)
    {
        File.WriteAllText(_path, content);
        var store = new JsonSuspendedProcessStore(_path);

        Assert.Empty(store.GetAll());
        Assert.Equal(content, File.ReadAllText(_path + ".bad"));
        Assert.True(store.TrySet(Frozen(1)));
    }

    [Fact]
    public void Failed_write_is_reported_and_forgotten()
    {
        var file = _folder.PathTo("file");
        File.WriteAllText(file, "x");
        var store = new JsonSuspendedProcessStore(Path.Combine(file, "suspended.json"));

        Assert.False(store.TrySet(Frozen(1)));
        Assert.Null(store.Find(Frozen(1).Key));
    }

    [Fact]
    public void Unreadable_file_is_not_overwritten()
    {
        Assert.True(new JsonSuspendedProcessStore(_path).TrySet(Frozen(1)));
        var store = new JsonSuspendedProcessStore(_path);

        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(store.TrySet(Frozen(2)));

        Assert.Equal(Frozen(1), Assert.Single(store.GetAll()));
    }

    [Fact]
    public void Prune_removes_only_those_missing_from_a_later_snapshot()
    {
        var store = new JsonSuspendedProcessStore(_path);
        store.TrySet(Frozen(1));
        store.TrySet(Frozen(2));
        store.TrySet(Frozen(3) with { SuspendedAtUtc = Noon.AddMinutes(2) });
        var alive = new ProcessSample { Key = Frozen(1).Key, ParentPid = 0, ImageName = "app.exe" };

        store.Prune(new ProcessSnapshot(Noon.AddMinutes(1), 1, []));
        Assert.Equal(3, store.GetAll().Count);

        store.Prune(new ProcessSnapshot(Noon.AddMinutes(1), 1, [alive]));
        Assert.Equal("1 3", string.Join(' ', store.GetAll().Select(x => x.Key.Pid).Order()));
    }

    private static SuspendedProcess Frozen(int pid) => new(new ProcessKey(pid, 100), "приложение.exe", 1, Noon);
}
