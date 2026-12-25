using Vahter.Core.History;

namespace Vahter.Storage;

/// <summary>Время лежит в тех же единицах, что и у TimeSpan: суммы сходятся точно, без ошибок округления.</summary>
internal sealed class UsageStore(Database database) : IUsageStore
{
    public Task<UsageProgress> GetProgressAsync(CancellationToken cancellationToken) => database.ReadAsync(
        connection => new UsageProgress(
            ToTime(connection.Number("SELECT run_until FROM usage_progress")),
            ToTime(connection.Number("SELECT focus_until FROM usage_progress"))),
        cancellationToken);

    public Task AddAsync(IReadOnlyList<UsageQuarter> quarters, UsageProgress progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quarters);
        ArgumentNullException.ThrowIfNull(progress);

        // До записи: иначе половина прибавки могла бы лечь не в ту четверть
        var numbers = quarters.Select(x => ToNumber(x.StartUtc)).ToList();
        return Task.Run(() => Add(quarters, numbers, progress), cancellationToken);
    }

    public Task<UsageReport> ReadAsync(TimeRange range, int limit, CancellationToken cancellationToken)
    {
        (string, object?)[] bounds = [("$from", FirstQuarter(range.FromUtc)), ("$to", FirstQuarter(range.ToUtc))];
        return database.ReadAsync(
            connection =>
            {
                var rows = connection.List(
                    """
                    SELECT key, name, path, run, active, seen_active
                    FROM (SELECT program, sum(run) AS run, sum(active) AS active
                      FROM usage_15m WHERE t >= $from AND t < $to GROUP BY program)
                    JOIN program ON program.id = program
                    ORDER BY active DESC, run DESC, key LIMIT $limit
                    """,
                    static row => new UsageRow(
                        new UsageProgram(row.GetString(0), row.GetString(1), row.GetString(2)),
                        TimeSpan.FromTicks(row.GetInt64(3)),
                        TimeSpan.FromTicks(row.GetInt64(4)),
                        row.GetBoolean(5)),
                    cancellationToken,
                    [.. bounds, ("$limit", limit)]);
                var total = connection.Number("SELECT count(DISTINCT program) FROM usage_15m WHERE t >= $from AND t < $to", bounds) ?? 0;
                var known = connection.List(
                    """
                    SELECT coalesce(sum(run_known), 0), coalesce(sum(focus_known), 0), coalesce(sum(away), 0)
                    FROM coverage_15m WHERE t >= $from AND t < $to
                    """,
                    static row => (Run: row.GetInt64(0), Focus: row.GetInt64(1), Away: row.GetInt64(2)),
                    cancellationToken,
                    bounds)[0];
                return new UsageReport(
                    rows,
                    (int)total - rows.Count,
                    TimeSpan.FromTicks(known.Run),
                    TimeSpan.FromTicks(known.Focus),
                    TimeSpan.FromTicks(known.Away));
            },
            cancellationToken);
    }

    private static DateTime? ToTime(long? fileTime) => fileTime is { } value ? DateTime.FromFileTimeUtc(value) : null;

    /// <summary>Номер первой четверти, которая начинается не раньше этого времени.</summary>
    private static long FirstQuarter(DateTime utc)
    {
        var ticks = (utc - DateTime.UnixEpoch).Ticks;
        const long Quarter = Units.SecondsInQuarter * TimeSpan.TicksPerSecond;
        return (ticks + Quarter - 1) / Quarter;
    }

    private static long ToNumber(DateTime startUtc)
    {
        var number = FirstQuarter(startUtc);
        return startUtc.Kind == DateTimeKind.Utc && Units.FromSecond(number * Units.SecondsInQuarter) == startUtc
            ? number
            : throw new ArgumentException("Четверть часа должна начинаться в :00, :15, :30 или :45 по UTC", nameof(startUtc));
    }

    private void Add(IReadOnlyList<UsageQuarter> quarters, List<long> numbers, UsageProgress progress) => database.Write(connection =>
    {
        using var program = new Statement(
            connection,
            """
            INSERT INTO program(key, name, path, seen_active) VALUES($key, $name, $path, $active)
            ON CONFLICT(key) DO UPDATE SET
              name = excluded.name, path = excluded.path, seen_active = max(seen_active, excluded.seen_active)
            RETURNING id
            """,
            "$key", "$name", "$path", "$active");
        using var usage = new Statement(
            connection,
            """
            INSERT INTO usage_15m(t, program, run, active) VALUES($t, $program, $run, $active)
            ON CONFLICT(t, program) DO UPDATE SET run = run + excluded.run, active = active + excluded.active
            """,
            "$t", "$program", "$run", "$active");
        using var coverage = new Statement(
            connection,
            """
            INSERT INTO coverage_15m(t, run_known, focus_known, away) VALUES($t, $run, $focus, $away)
            ON CONFLICT(t) DO UPDATE SET run_known = run_known + excluded.run_known,
              focus_known = focus_known + excluded.focus_known, away = away + excluded.away
            """,
            "$t", "$run", "$focus", "$away");

        for (var i = 0; i < quarters.Count; i++)
        {
            var quarter = quarters[i];
            foreach (var item in quarter.Programs)
            {
                var id = program.RunForId(item.Program.Key, item.Program.Name, item.Program.Path, item.Active > TimeSpan.Zero ? 1 : 0);
                usage.Run(numbers[i], id, item.Running.Ticks, item.Active.Ticks);
            }

            coverage.Run(numbers[i], quarter.RunKnown.Ticks, quarter.FocusKnown.Ticks, quarter.Away.Ticks);
        }

        connection.Run(
            """
            INSERT INTO usage_progress(id, run_until, focus_until) VALUES(1, $run, $focus)
            ON CONFLICT(id) DO UPDATE SET run_until = excluded.run_until, focus_until = excluded.focus_until
            """,
            ("$run", progress.RunUntilUtc?.ToFileTimeUtc()),
            ("$focus", progress.FocusUntilUtc?.ToFileTimeUtc()));
    });
}
