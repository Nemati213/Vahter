using Vahter.Core.History;

namespace Vahter.Storage;

/// <summary>
/// История в одном файле SQLite: нагрузка, действия, нехватка памяти и время работы программ.
/// Один файл открывает на запись только один процесс.
/// </summary>
public sealed class HistoryStore : IAsyncDisposable
{
    private readonly Database _database;
    private readonly HistoryWriter _writer;

    private HistoryStore(Database database, HistoryOptions options, TimeProvider time)
    {
        _database = database;
        _writer = new HistoryWriter(database, options, time);
        Reader = new HistoryReader(database, options);
        Usage = new UsageStore(database);
    }

    /// <summary>Не <see cref="HistoryState.Ready"/>: запись ничего не делает, а чтение бросает <see cref="IOException"/>.</summary>
    public HistoryState State => _database.State;

    public IHistoryWriter Writer => _writer;

    public IHistoryReader Reader { get; }

    public IUsageStore Usage { get; }

    /// <summary>
    /// Открывает файл или создаёт новый. Исключений не бросает: что вышло, говорит <see cref="State"/>.
    /// Испорченный файл откладывается рядом с окончанием <c>.bad</c>, а история начинается заново.
    /// </summary>
    public static HistoryStore Open(string path, TimeProvider time) => Open(path, time, new HistoryOptions());

    internal static HistoryStore Open(string path, TimeProvider time, HistoryOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(time);

        return new HistoryStore(Database.Open(path, options), options, time);
    }

    /// <summary>
    /// Докуда записана нагрузка: отсюда до запуска Vahter не работал. null, если замеров ещё нет.
    /// Не прочиталось: <see cref="IOException"/>.
    /// </summary>
    public Task<DateTime?> GetRecordedUntilAsync(CancellationToken cancellationToken) => _database.ReadAsync(
        static connection => Recorded.Read(connection).End is { } second ? Units.FromSecond(second) : (DateTime?)null,
        cancellationToken);

    /// <summary>Дописывает то, что осталось в памяти, и отпускает файл.</summary>
    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync().ConfigureAwait(false);
        _database.Dispose();
    }

    /// <summary>Пишет накопленное, не дожидаясь срока.</summary>
    internal bool Flush() => _writer.Flush();
}
