using Vahter.Core.Processes;
using Vahter.Core.Rules;
using Vahter.Core.Tests.Journal;

namespace Vahter.Core.Tests.Rules;

public sealed class JsonSlowedStoreTests : IDisposable
{
    private static readonly SlowedProcess One = new(new ProcessKey(7, 133_000_000_000_000_001), new DateTime(2027, 1, 1, 12, 0, 0, 123, DateTimeKind.Utc));
    private static readonly SlowedProcess Two = new(new ProcessKey(8, 133_000_000_000_000_002), new DateTime(2027, 1, 1, 12, 0, 5, DateTimeKind.Utc));

    private readonly TempFolder _folder = new();
    private readonly string _path;

    public JsonSlowedStoreTests() => _path = _folder.PathTo("slowed.json");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void List_survives_a_restart_and_is_replaced_whole()
    {
        Assert.Empty(new JsonSlowedStore(_path).Get()!);
        Assert.True(new JsonSlowedStore(_path).TrySet([One, Two]));
        Assert.Equal([One, Two], new JsonSlowedStore(_path).Get());

        Assert.True(new JsonSlowedStore(_path).TrySet([Two]));
        Assert.Equal([Two], new JsonSlowedStore(_path).Get());
        Assert.Equal(_path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!)));
    }

    [Theory]
    [InlineData("{ не json")]
    [InlineData("null")]
    public void Broken_file_is_put_aside(string text)
    {
        File.WriteAllText(_path, text);

        Assert.Empty(new JsonSlowedStore(_path).Get()!);
        Assert.Equal(text, File.ReadAllText(_path + ".bad"));
        Assert.True(new JsonSlowedStore(_path).TrySet([One]));
    }

    [Fact]
    public void Busy_file_is_not_an_empty_one()
    {
        var store = new JsonSlowedStore(_path);
        Assert.True(store.TrySet([One]));
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(store.Get());
            Assert.False(store.TrySet([Two]));
        }

        Assert.Equal([One], store.Get());
    }
}
