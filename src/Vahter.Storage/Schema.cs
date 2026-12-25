using Microsoft.Data.Sqlite;

namespace Vahter.Storage;

/// <summary>
/// Таблицы и переход со старых версий. Время: <c>t</c> в замерах это секунды Unix, в <c>usage_15m</c> и <c>coverage_15m</c>
/// номер четверти часа от 1970 года, всё остальное FILETIME, как в ProcessKey. Значения enum лежат своими именами:
/// переименовал или добавил значение, добавь и шаг, иначе прежняя версия споткнётся о незнакомое имя.
/// </summary>
internal static class Schema
{
    private const string Sample =
        """
        (t INTEGER NOT NULL, p INTEGER NOT NULL, cpu_ms INTEGER NOT NULL, cpu_max INTEGER NOT NULL,
          private_kb INTEGER NOT NULL, ws_kb INTEGER NOT NULL, read_kb INTEGER NOT NULL, write_kb INTEGER NOT NULL,
          PRIMARY KEY(t, p)) STRICT, WITHOUT ROWID;
        """;

    // Ключ замеров (t, p), а не (p, t): так пачка ложится в конец таблицы и пишется в девять раз быстрее.
    // cpu_max в сотых долях процента.
    private const string First =
        $"""
        CREATE TABLE process(id INTEGER PRIMARY KEY, pid INTEGER NOT NULL, created INTEGER NOT NULL,
          parent_pid INTEGER, parent_created INTEGER, name TEXT NOT NULL, path TEXT,
          exited INTEGER, exit_code INTEGER, UNIQUE(pid, created)) STRICT;
        CREATE TABLE sample_5s{Sample}
        CREATE TABLE sample_1m{Sample}
        CREATE TABLE sample_1h{Sample}
        CREATE TABLE action(id INTEGER PRIMARY KEY, t INTEGER NOT NULL, action TEXT NOT NULL,
          pid INTEGER NOT NULL, created INTEGER NOT NULL, name TEXT, path TEXT, initiator TEXT NOT NULL, rule TEXT,
          outcome TEXT NOT NULL, reason TEXT NOT NULL, error INTEGER NOT NULL, argument TEXT) STRICT;
        CREATE INDEX action_t ON action(t);
        CREATE TABLE memory_event(id INTEGER PRIMARY KEY, t INTEGER NOT NULL, available INTEGER NOT NULL,
          commit_total INTEGER NOT NULL, commit_limit INTEGER NOT NULL, culprits TEXT NOT NULL) STRICT;
        CREATE INDEX memory_event_t ON memory_event(t);
        CREATE TABLE gap(id INTEGER PRIMARY KEY, t_from INTEGER NOT NULL, t_to INTEGER NOT NULL, reason TEXT NOT NULL) STRICT;
        CREATE INDEX gap_to ON gap(t_to);

        CREATE TABLE program(id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, name TEXT NOT NULL,
          path TEXT NOT NULL, seen_active INTEGER NOT NULL) STRICT;
        CREATE TABLE usage_15m(t INTEGER NOT NULL, program INTEGER NOT NULL, run INTEGER NOT NULL,
          active INTEGER NOT NULL, PRIMARY KEY(t, program)) STRICT, WITHOUT ROWID;
        CREATE TABLE coverage_15m(t INTEGER PRIMARY KEY, run_known INTEGER NOT NULL,
          focus_known INTEGER NOT NULL, away INTEGER NOT NULL) STRICT;
        CREATE TABLE usage_progress(id INTEGER PRIMARY KEY CHECK(id = 1), run_until INTEGER, focus_until INTEGER) STRICT;
        """;

    /// <summary>Шаг номер N переводит версию N в N + 1. Выпущенный шаг не менять, а добавлять следующий.</summary>
    private static readonly string[] Steps = [First];

    public static int Version => Steps.Length;

    public static long ReadVersion(SqliteConnection connection) => connection.Number("PRAGMA user_version") ?? 0;

    public static void Upgrade(SqliteConnection connection)
    {
        for (var version = (int)ReadVersion(connection); version < Steps.Length; version++)
        {
            using var transaction = connection.BeginTransaction();
            connection.Run(Steps[version]);
            connection.Run($"PRAGMA user_version = {version + 1}");
            transaction.Commit();
        }
    }
}
