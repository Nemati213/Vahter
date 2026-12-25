using Microsoft.Data.Sqlite;
using Vahter.Core.History;
using Vahter.Core.Processes;
using Vahter.Core.Tests.Journal;

namespace Vahter.Storage.Tests;

/// <summary>Часы, которые стоят, пока их не переведут. Таймеры у них настоящие.</summary>
internal sealed class StoppedClock : TimeProvider
{
    public DateTime Now { get; set; } = StoreFixture.Noon;

    public override DateTimeOffset GetUtcNow() => new(Now);
}

/// <summary>База во временной папке на один тест. Сама по себе на диск не пишет: только по <see cref="HistoryStore.Flush"/>.</summary>
public abstract class StoreFixture : IAsyncLifetime
{
    public static readonly DateTime Noon = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempFolder _folder = new();

    private protected StoreFixture() => Path = _folder.PathTo("history.db");

    protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

    protected string Path { get; }

    private protected StoppedClock Clock { get; } = new();

    private protected HistoryOptions Options { get; set; } =
        new() { FlushInterval = TimeSpan.FromDays(1), BusySeconds = 1, Processors = 10, MaxPendingBatches = 10_000 };

    protected HistoryStore Store { get; private set; } = null!;

    public async ValueTask InitializeAsync() => await ReopenAsync();

    public async ValueTask DisposeAsync()
    {
        await Store.DisposeAsync();
        _folder.Dispose();
        GC.SuppressFinalize(this);
    }

    protected async Task ReopenAsync()
    {
        if (Store is not null)
            await Store.DisposeAsync();
        Store = HistoryStore.Open(Path, Clock, Options);
    }

    protected static ProcessKey Key(int pid) => new(pid, Noon.AddDays(-1).ToFileTimeUtc());

    /// <summary>Замер за пять секунд.</summary>
    protected static LoadBatch Batch(DateTime from, params IReadOnlyList<ProcessLoad> items) =>
        new(new TimeRange(from, from + LoadBatch.Step), items);

    /// <param name="cpu">Загрузка от всей машины: у неё в тестах десять ядер, значит 1% за 5 секунд это 500 мс.</param>
    protected static ProcessLoad Load(int pid, double cpu = 1, int megabytes = 1, int kilobytes = 0) => new()
    {
        Key = Key(pid),
        ImageName = $"p{pid}.exe",
        ImagePath = $@"C:\Apps\p{pid}.exe",
        CpuTime = TimeSpan.FromMilliseconds(500 * cpu),
        PeakCpuPercent = cpu * 2,
        PrivateBytes = megabytes * 1024L * 1024,
        WorkingSetBytes = megabytes * 512L * 1024,
        ReadBytes = kilobytes * 1024L,
        WriteBytes = 0,
    };

    /// <summary>Непрерывная работа одного процесса.</summary>
    protected void Work(DateTime from, TimeSpan duration, params IReadOnlyList<ProcessLoad> items)
    {
        for (var at = from; at < from + duration; at += LoadBatch.Step)
            Store.Writer.Enqueue(Batch(at, items));
    }

    protected long Query(string sql)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    protected SqliteConnection Connect()
    {
        var connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        return connection;
    }
}
