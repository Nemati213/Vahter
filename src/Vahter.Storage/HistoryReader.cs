using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Storage;

internal sealed class HistoryReader(Database database, HistoryOptions options) : IHistoryReader
{
    public HistoryState State => database.State;

    public long SizeBytes => database.SizeBytes;

    public Task<TopConsumers> GetTopAsync(TimeRange range, LoadKind by, int limit, CancellationToken cancellationToken)
    {
        var order = by switch
        {
            LoadKind.Cpu => "cpu",
            LoadKind.Memory => "private",
            LoadKind.Io => "read + write",
            _ => throw new ArgumentOutOfRangeException(nameof(by)),
        };

        return database.ReadAsync(
            connection =>
            {
                var recorded = Recorded.Read(connection);
                var grid = Grid.Choose(range, IpcProtocol.MaxHistoryPoints, recorded);
                var rows = connection.List(
                    $"""
                    SELECT pid, created, name, path, cpu, private, ws, read, write
                    FROM (SELECT p, sum(cpu_ms) AS cpu, max(private_kb) AS private, max(ws_kb) AS ws,
                        sum(read_kb) AS read, sum(write_kb) AS write
                      FROM {grid.Tier.Table} WHERE t >= $from AND t < $to GROUP BY p)
                    JOIN process ON process.id = p
                    ORDER BY {order} DESC, pid, created LIMIT $limit
                    """,
                    static row => new ConsumerRow(
                        new ProcessKey(row.GetInt32(0), row.GetInt64(1)),
                        row.GetString(2),
                        row.Text(3),
                        TimeSpan.FromMilliseconds(row.GetInt64(4)),
                        Units.ToBytes(row.GetInt64(5)),
                        Units.ToBytes(row.GetInt64(6)),
                        Units.ToBytes(row.GetInt64(7)),
                        Units.ToBytes(row.GetInt64(8))),
                    cancellationToken,
                    ("$from", grid.From),
                    ("$to", grid.To),
                    ("$limit", limit));
                return new TopConsumers(rows, Gaps.Read(connection, range, grid, recorded).Visible(grid.Step));
            },
            cancellationToken);
    }

    public Task<ProcessHistory> GetProcessAsync(
        ProcessKey key, TimeRange range, int maxPoints, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPoints, 1);

        return database.ReadAsync(
            connection =>
            {
                var recorded = Recorded.Read(connection);
                var grid = Grid.Choose(range, maxPoints, recorded);
                var gaps = Gaps.Read(connection, range, grid, recorded);

                // Самые подробные строки берутся как есть: их начало не прижато к сетке
                var start = grid.Step == Tier.Seconds.Step ? "t" : "$from + (t - $from) / $step * $step";
                var points = connection.List(
                    $"""
                    SELECT {start} AS start, sum(cpu_ms), max(cpu_max), max(private_kb), max(ws_kb), sum(read_kb), sum(write_kb)
                    FROM {grid.Tier.Table}
                    WHERE t >= $from AND t < $to AND p = (SELECT id FROM process WHERE pid = $pid AND created = $created)
                    GROUP BY start ORDER BY start LIMIT $max
                    """,
                    row =>
                    {
                        var from = row.GetInt64(0);
                        var known = Math.Max(gaps.KnownSeconds(from, from + grid.Step), Tier.Seconds.Step);
                        return new HistoryPoint(
                            Units.FromSecond(from),
                            Math.Clamp(row.GetInt64(1) / 10.0 / known / options.Processors, 0, 100),
                            row.GetInt64(2) / 100.0,
                            Units.ToBytes(row.GetInt64(3)),
                            Units.ToBytes(row.GetInt64(4)),
                            Units.ToBytes(row.GetInt64(5)),
                            Units.ToBytes(row.GetInt64(6)));
                    },
                    cancellationToken,
                    ("$from", grid.From),
                    ("$to", grid.To),
                    ("$step", grid.Step),
                    ("$pid", key.Pid),
                    ("$created", key.CreateTime),
                    ("$max", maxPoints));
                return new ProcessHistory(TimeSpan.FromSeconds(grid.Step), points, gaps.Visible(grid.Step));
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<JournalEntry>> GetActionsAsync(TimeRange range, int limit, CancellationToken cancellationToken) =>
        ReadRecentAsync(
            """
            SELECT t, action, pid, created, name, path, initiator, rule, outcome, reason, error, argument
            FROM action WHERE t >= $from AND t < $to ORDER BY t DESC, id DESC LIMIT $limit
            """,
            ToEntry,
            range,
            limit,
            cancellationToken);

    public Task<IReadOnlyList<MemoryEvent>> GetMemoryEventsAsync(TimeRange range, int limit, CancellationToken cancellationToken) =>
        ReadRecentAsync(
            """
            SELECT t, available, commit_total, commit_limit, culprits
            FROM memory_event WHERE t >= $from AND t < $to ORDER BY t DESC, id DESC LIMIT $limit
            """,
            static row => new MemoryEvent(
                DateTime.FromFileTimeUtc(row.GetInt64(0)),
                row.GetInt64(1),
                row.GetInt64(2),
                row.GetInt64(3),
                JsonSerializer.Deserialize(row.GetString(4), StorageJson.Default.IReadOnlyListMemoryEventCulprit) ?? []),
            range,
            limit,
            cancellationToken);

    private static JournalEntry ToEntry(SqliteDataReader row) => new()
    {
        AtUtc = DateTime.FromFileTimeUtc(row.GetInt64(0)),
        Action = Enum.Parse<ProcessAction>(row.GetString(1)),
        Target = new ProcessKey(row.GetInt32(2), row.GetInt64(3)),
        TargetName = row.Text(4),
        TargetPath = row.Text(5),
        Initiator = new ActionInitiator(Enum.Parse<InitiatorKind>(row.GetString(6)), row.Text(7)),
        Result = new ActionResult(
            Enum.Parse<ActionOutcome>(row.GetString(8)), Enum.Parse<RefusalReason>(row.GetString(9)), row.GetInt32(10)),
        Argument = row.Text(11),
    };

    private Task<IReadOnlyList<T>> ReadRecentAsync<T>(
        string sql, Func<SqliteDataReader, T> read, TimeRange range, int limit, CancellationToken cancellationToken) =>
        database.ReadAsync<IReadOnlyList<T>>(
            connection => connection.List(
                sql,
                read,
                cancellationToken,
                ("$from", range.FromUtc.ToFileTimeUtc()),
                ("$to", range.ToUtc.ToFileTimeUtc()),
                ("$limit", limit)),
            cancellationToken);
}
