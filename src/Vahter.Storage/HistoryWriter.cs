using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Vahter.Core.History;
using Vahter.Core.Journal;
using Vahter.Core.Processes;

namespace Vahter.Storage;

/// <summary>Копит замеры в памяти и раз в минуту пишет их одной пачкой. Что не записалось, остаётся до следующего раза.</summary>
internal sealed class HistoryWriter : IHistoryWriter, IAsyncDisposable
{
    private const int FileIsFull = 13;
    private const string InsertGap = "INSERT INTO gap(t_from, t_to, reason) VALUES($from, $to, $reason)";

    private readonly Database _database;
    private readonly HistoryOptions _options;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    // Очереди. Под этим замком на диск не ходим
    private readonly Lock _gate = new();
    private Pending _pending = new();

    // Одна запись за раз, иначе вернувшееся в очередь встало бы не на своё место
    private readonly Lock _flushing = new();
    private List<ProcessExited> _unmatchedExits = [];
    private DateTime _nextCleanupUtc = DateTime.MinValue;
    private DateTime _nextUnusedUtc = DateTime.MinValue;
    private bool _disposed;

    public HistoryWriter(Database database, HistoryOptions options, TimeProvider time)
    {
        _database = database;
        _options = options;
        _time = time;
        _loop = IsReady ? Task.Run(RunAsync) : Task.CompletedTask;
    }

    private bool IsReady => _database.State == HistoryState.Ready;

    public void Enqueue(LoadBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (!batch.Range.IsValid)
            throw new ArgumentException("Границы замера должны быть в UTC и по порядку", nameof(batch));

        Add(pending => pending.Batches.Add(batch));
    }

    public void Enqueue(ProcessExited exited)
    {
        ArgumentNullException.ThrowIfNull(exited);
        Add(pending => pending.Exits.Add(exited));
    }

    public Task RecordActionAsync(JournalEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Разобрать до очереди: негодная запись должна упасть здесь, а не застрять в ней навсегда
        (string, object?)[] values =
        [
            ("$t", entry.AtUtc.ToFileTimeUtc()),
            ("$action", entry.Action.ToString()),
            ("$pid", entry.Target.Pid),
            ("$created", entry.Target.CreateTime),
            ("$name", entry.TargetName),
            ("$path", entry.TargetPath),
            ("$initiator", entry.Initiator.Kind.ToString()),
            ("$rule", entry.Initiator.RuleName),
            ("$outcome", entry.Result.Outcome.ToString()),
            ("$reason", entry.Result.Reason.ToString()),
            ("$error", entry.Result.ErrorCode),
            ("$argument", entry.Argument),
        ];
        return RecordAsync(
            """
            INSERT INTO action(t, action, pid, created, name, path, initiator, rule, outcome, reason, error, argument)
            VALUES($t, $action, $pid, $created, $name, $path, $initiator, $rule, $outcome, $reason, $error, $argument)
            """,
            values,
            cancellationToken);
    }

    public Task RecordMemoryEventAsync(MemoryEvent memory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(memory);

        return RecordAsync(
            """
            INSERT INTO memory_event(t, available, commit_total, commit_limit, culprits)
            VALUES($t, $available, $total, $limit, $culprits)
            """,
            [
                ("$t", memory.AtUtc.ToFileTimeUtc()),
                ("$available", memory.AvailablePhysical),
                ("$total", memory.CommitTotal),
                ("$limit", memory.CommitLimit),
                ("$culprits", JsonSerializer.Serialize(memory.Culprits, StorageJson.Default.IReadOnlyListMemoryEventCulprit)),
            ],
            cancellationToken);
    }

    public Task RecordGapAsync(HistoryGap gap, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gap);
        if (!gap.Range.IsValid)
            throw new ArgumentException("Границы пробела должны быть в UTC и по порядку", nameof(gap));

        return RecordAsync(InsertGap, GapValues(gap), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        await Task.Run(() => Flush()).ConfigureAwait(false);
        _stop.Dispose();
    }

    private static (string, object?)[] GapValues(HistoryGap gap) =>
    [
        ("$from", gap.Range.FromUtc.ToFileTimeUtc()),
        ("$to", gap.Range.ToUtc.ToFileTimeUtc()),
        ("$reason", gap.Reason.ToString()),
    ];

    /// <summary>Пишет всё, что накопилось.</summary>
    /// <param name="onlyRecords">Только действия, события и пробелы, а замеры оставить до своей пачки.</param>
    /// <returns>false, если диск не принял. Тогда всё осталось в очереди.</returns>
    internal bool Flush(bool onlyRecords = false)
    {
        if (!IsReady)
            return true;

        lock (_flushing)
        {
            Pending work;
            lock (_gate)
            {
                work = _pending;
                _pending = new Pending();
                if (onlyRecords)
                {
                    _pending = work;
                    work = new Pending { Records = _pending.Records };
                    _pending.Records = [];
                }
            }

            List<ProcessExited> exits = onlyRecords ? [] : [.. _unmatchedExits, .. work.Exits];
            List<ProcessExited> unmatched = [];
            try
            {
                _database.Write(connection =>
                {
                    foreach (var (sql, values) in work.Records)
                        connection.Run(sql, values);
                    if (work.Lost is { } lost)
                        connection.Run(InsertGap, GapValues(new HistoryGap(lost, GapReason.WriteFailed)));

                    SaveBatches(connection, work.Batches);
                    unmatched = SaveExits(connection, exits);
                });
            }
            catch (IOException e)
            {
                PutBack(work);
                if (e.InnerException is SqliteException { SqliteErrorCode: FileIsFull })
                    TryFreeSpace();
                return false;
            }

            if (onlyRecords)
                return true;

            // Процесс мог выйти раньше, чем пришёл его последний замер. Один раз подождать можно, дальше он никому не нужен
            var fresh = work.Exits.ToHashSet();
            _unmatchedExits = unmatched.FindAll(fresh.Contains);
            TidyUp();
            return true;
        }
    }

    private static void SaveBatches(SqliteConnection connection, List<LoadBatch> batches)
    {
        if (batches.Count == 0)
            return;

        var ids = SaveProcesses(connection, batches);
        foreach (var tier in Tier.All)
        {
            var rows = new Dictionary<(long T, long P), Row>();
            foreach (var batch in batches)
            {
                var t = tier.StartOf(Units.ToSecond(batch.Range.FromUtc));
                foreach (var item in batch.Items)
                {
                    var key = (t, ids[item.Key]);
                    rows[key] = rows.GetValueOrDefault(key).Add(item);
                }
            }

            using var insert = new Statement(
                connection,
                $"""
                INSERT INTO {tier.Table}(t, p, cpu_ms, cpu_max, private_kb, ws_kb, read_kb, write_kb)
                VALUES($t, $p, $cpu, $max, $private, $ws, $read, $write)
                ON CONFLICT(t, p) DO UPDATE SET
                  cpu_ms = cpu_ms + excluded.cpu_ms, cpu_max = max(cpu_max, excluded.cpu_max),
                  private_kb = max(private_kb, excluded.private_kb), ws_kb = max(ws_kb, excluded.ws_kb),
                  read_kb = read_kb + excluded.read_kb, write_kb = write_kb + excluded.write_kb
                """,
                "$t", "$p", "$cpu", "$max", "$private", "$ws", "$read", "$write");
            foreach (var ((t, p), row) in rows)
            {
                insert.Run(
                    t,
                    p,
                    (long)Math.Round(row.Cpu.TotalMilliseconds),
                    (long)Math.Round(row.PeakCpuPercent * 100),
                    Units.ToKilobytes(row.PrivateBytes),
                    Units.ToKilobytes(row.WorkingSetBytes),
                    Units.ToKilobytes(row.ReadBytes),
                    Units.ToKilobytes(row.WriteBytes));
            }
        }
    }

    private static Dictionary<ProcessKey, long> SaveProcesses(SqliteConnection connection, List<LoadBatch> batches)
    {
        var latest = new Dictionary<ProcessKey, ProcessLoad>();
        foreach (var item in batches.SelectMany(batch => batch.Items))
            latest[item.Key] = item;

        using var insert = new Statement(
            connection,
            """
            INSERT INTO process(pid, created, parent_pid, parent_created, name, path)
            VALUES($pid, $created, $parentPid, $parentCreated, $name, $path)
            ON CONFLICT(pid, created) DO UPDATE SET
              parent_pid = coalesce(parent_pid, excluded.parent_pid),
              parent_created = coalesce(parent_created, excluded.parent_created),
              path = coalesce(excluded.path, path)
            RETURNING id
            """,
            "$pid", "$created", "$parentPid", "$parentCreated", "$name", "$path");
        return latest.ToDictionary(
            x => x.Key,
            x => insert.RunForId(
                x.Key.Pid, x.Key.CreateTime, x.Value.Parent?.Pid, x.Value.Parent?.CreateTime, x.Value.ImageName, x.Value.ImagePath));
    }

    /// <returns>Те, кого в истории нет.</returns>
    private static List<ProcessExited> SaveExits(SqliteConnection connection, List<ProcessExited> exits)
    {
        using var update = new Statement(
            connection,
            "UPDATE process SET exited = $exited, exit_code = $code WHERE pid = $pid AND created = $created",
            "$exited", "$code", "$pid", "$created");
        return exits.FindAll(x => update.Run(x.AtUtc.ToFileTimeUtc(), x.ExitCode, x.Key.Pid, x.Key.CreateTime) == 0);
    }

    private async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(_options.FlushInterval, _time, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_stop.IsCancellationRequested)
                return;

            Flush();
        }
    }

    private void Add(Action<Pending> add)
    {
        if (!IsReady)
            return;

        lock (_gate)
        {
            add(_pending);
            _pending.Trim(_options);
        }
    }

    private Task RecordAsync(string sql, (string, object?)[] values, CancellationToken cancellationToken)
    {
        Add(pending => pending.Records.Add((sql, values)));
        return IsReady ? Task.Run(() => Flush(onlyRecords: true), cancellationToken) : Task.CompletedTask;
    }

    private void PutBack(Pending work)
    {
        lock (_gate)
        {
            work.Append(_pending);
            work.Trim(_options);
            _pending = work;
        }
    }

    private void TidyUp()
    {
        var now = _time.GetUtcNow().UtcDateTime;
        try
        {
            // По отдельности: между ними может вклиниться время работы программ
            _database.Write(connection => Cleanup.FreeSpace(connection, _options.MaxFileBytes));
            if (now >= _nextCleanupUtc)
            {
                _database.Write(connection => Cleanup.DeleteOld(connection, now));
                _nextCleanupUtc = now + _options.CleanupInterval;
            }

            if (now >= _nextUnusedUtc)
            {
                _database.Write(Cleanup.DeleteUnused);
                _nextUnusedUtc = now + _options.UnusedInterval;
            }
        }
        catch (IOException)
        {
            // Замеры уже записаны, а убрать старое можно и через минуту
        }
    }

    private void TryFreeSpace()
    {
        try
        {
            _database.Write(connection => Cleanup.FreeSpace(connection, _options.MaxFileBytes, isFull: true));
        }
        catch (IOException)
        {
            // Кончился не предел файла, а место на диске: удалить без него тоже нельзя
        }
    }

    private readonly record struct Row(
        TimeSpan Cpu, double PeakCpuPercent, long PrivateBytes, long WorkingSetBytes, long ReadBytes, long WriteBytes)
    {
        public Row Add(ProcessLoad load) => new(
            Cpu + load.CpuTime,
            Math.Max(PeakCpuPercent, load.PeakCpuPercent),
            Math.Max(PrivateBytes, load.PrivateBytes),
            Math.Max(WorkingSetBytes, load.WorkingSetBytes),
            ReadBytes + load.ReadBytes,
            WriteBytes + load.WriteBytes);
    }

    /// <summary>Что ждёт записи.</summary>
    private sealed class Pending
    {
        public List<LoadBatch> Batches { get; } = [];

        public List<ProcessExited> Exits { get; } = [];

        public List<(string Sql, (string, object?)[] Values)> Records { get; set; } = [];

        /// <summary>За какое время замеры пришлось выбросить.</summary>
        public TimeRange? Lost { get; private set; }

        public void Append(Pending later)
        {
            Batches.AddRange(later.Batches);
            Exits.AddRange(later.Exits);
            Records.AddRange(later.Records);
            if (later.Lost is { } lost)
                Lose(lost);
        }

        /// <summary>Диск может не отвечать долго, а память не бесконечна: первыми уходят самые старые.</summary>
        public void Trim(HistoryOptions options)
        {
            var extra = Batches.Count - options.MaxPendingBatches;
            if (extra > 0)
            {
                foreach (var batch in Batches.Take(extra))
                    Lose(batch.Range);
                Batches.RemoveRange(0, extra);
            }

            // За 15 минут процессов выходит несколько тысяч
            Exits.RemoveRange(0, Math.Max(0, Exits.Count - (options.MaxPendingRecords * 10)));
            Records.RemoveRange(0, Math.Max(0, Records.Count - options.MaxPendingRecords));
        }

        private void Lose(TimeRange range) => Lost = Lost is { } lost
            ? new TimeRange(
                lost.FromUtc < range.FromUtc ? lost.FromUtc : range.FromUtc,
                lost.ToUtc > range.ToUtc ? lost.ToUtc : range.ToUtc)
            : range;
    }
}

[JsonSerializable(typeof(IReadOnlyList<MemoryEventCulprit>))]
internal sealed partial class StorageJson : JsonSerializerContext;
