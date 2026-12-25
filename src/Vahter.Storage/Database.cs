using Microsoft.Data.Sqlite;
using Vahter.Core.History;

namespace Vahter.Storage;

/// <summary>
/// Файл SQLite. Пишет одно подключение и по очереди, читают отдельные и друг друга не ждут.
/// Ошибки SQLite наружу выходят как <see cref="IOException"/>.
/// </summary>
internal sealed class Database : IDisposable
{
    private const int Corrupt = 11;
    private const int NotADatabase = 26;
    private const int PageBytes = 4096;

    private readonly Lock _writing = new();
    private readonly string _path;
    private readonly string _readOnly;
    private readonly SqliteConnection? _writer;
    private bool _disposed;

    private Database(string path, HistoryOptions options, HistoryState state, SqliteConnection? writer)
    {
        _path = path;
        _readOnly = ConnectionString(path, SqliteOpenMode.ReadOnly, options);
        _writer = writer;
        State = state;
    }

    public HistoryState State { get; }

    public long SizeBytes => Length(_path) + Length(_path + "-wal");

    /// <summary>Исключений не бросает: чем кончилось, говорит <see cref="State"/>.</summary>
    public static Database Open(string path, HistoryOptions options)
    {
        path = Path.GetFullPath(path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                return OpenFile(path, options);
            }
            catch (SqliteException e) when (e.SqliteErrorCode is Corrupt or NotADatabase)
            {
                SetAside(path);
                return OpenFile(path, options);
            }
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new Database(path, options, HistoryState.Unavailable, writer: null);
        }
    }

    /// <summary>Всё или ничего: при ошибке файл остаётся таким, каким был.</summary>
    /// <exception cref="IOException">Не записалось.</exception>
    public void Write(Action<SqliteConnection> write)
    {
        lock (_writing)
        {
            if (_writer is null || _disposed)
                throw new IOException("История недоступна");

            try
            {
                using var transaction = _writer.BeginTransaction();
                write(_writer);
                transaction.Commit();
            }
            catch (SqliteException e)
            {
                throw new IOException("Не удалось записать историю", e);
            }
        }
    }

    /// <summary>Читает не в потоке вызвавшего. Всё внутри <paramref name="read"/> видит один и тот же момент.</summary>
    /// <exception cref="IOException">Не прочиталось.</exception>
    public Task<T> ReadAsync<T>(Func<SqliteConnection, T> read, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            if (_writer is null)
                throw new IOException("История недоступна");

            try
            {
                using var connection = new SqliteConnection(_readOnly);
                connection.Open();
                using var snapshot = connection.BeginTransaction(deferred: true);
                return read(connection);
            }
            catch (SqliteException e)
            {
                throw new IOException("Не удалось прочитать историю", e);
            }
        },
        cancellationToken);

    public void Dispose()
    {
        lock (_writing)
        {
            _disposed = true;
            _writer?.Dispose();
        }
    }

    private static Database OpenFile(string path, HistoryOptions options)
    {
        var connection = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadWriteCreate, options));
        try
        {
            connection.Open();

            // До любых настроек: они меняют файл, а файл новой версии трогать нельзя
            var version = Schema.ReadVersion(connection);
            if (version > Schema.Version)
            {
                connection.Dispose();
                return new Database(path, options, HistoryState.CreatedByNewerVersion, writer: null);
            }

            connection.Run(
                $"""
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA cache_size = -1024;
                PRAGMA journal_size_limit = {4 * 1024 * 1024};
                PRAGMA max_page_count = {options.MaxFileBytes / PageBytes};
                """);
            Schema.Upgrade(connection);
            return new Database(path, options, HistoryState.Ready, connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Испорченный файл не удаляется, а откладывается: вдруг его удастся прочитать.</summary>
    private static void SetAside(string path)
    {
        // Сам файл последним: чужой -wal рядом с новой базой SQLite принял бы за её продолжение
        foreach (var suffix in new[] { "-shm", "-wal", string.Empty })
        {
            if (File.Exists(path + suffix))
                File.Move(path + suffix, path + ".bad" + suffix, overwrite: true);
        }
    }

    // Без пула: иначе файл остаётся занятым и после закрытия
    private static string ConnectionString(string path, SqliteOpenMode mode, HistoryOptions options) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = options.BusySeconds,
        }.ToString();

    private static long Length(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : 0;
    }
}
