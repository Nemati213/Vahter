using Microsoft.Data.Sqlite;
using Vahter.Core.Ipc;
using Vahter.Core.Usage;

namespace Vahter.Storage;

/// <summary>
/// Удаляет отжившее. Вызывать внутри записи. Файл от этого не уменьшается: свободное место SQLite займёт сам,
/// а возвращать его Windows долго, и запись всё это время стояла бы.
/// </summary>
internal static class Cleanup
{
    private static readonly TimeSpan KeepRecords = IpcProtocol.MaxHistoryRange;
    private static readonly TimeSpan KeepUsage = TimeSpan.FromDays(UsageCalendar.KeptDays);

    /// <summary>То, что старше своего срока.</summary>
    public static void DeleteOld(SqliteConnection connection, DateTime nowUtc)
    {
        foreach (var tier in Tier.All)
            connection.Run($"DELETE FROM {tier.Table} WHERE t < $t", ("$t", Units.ToSecond(nowUtc - tier.Keep)));

        var records = (nowUtc - KeepRecords).ToFileTimeUtc();
        connection.Run("DELETE FROM action WHERE t < $t", ("$t", records));
        connection.Run("DELETE FROM memory_event WHERE t < $t", ("$t", records));
        connection.Run("DELETE FROM gap WHERE t_to < $t", ("$t", records));

        var quarter = Units.ToSecond(nowUtc - KeepUsage) / Units.SecondsInQuarter;
        connection.Run("DELETE FROM usage_15m WHERE t < $t", ("$t", quarter));
        connection.Run("DELETE FROM coverage_15m WHERE t < $t", ("$t", quarter));
    }

    /// <summary>Процессы и программы, о которых больше нет ни одной строки. Читает таблицы целиком, поэтому редко.</summary>
    public static void DeleteUnused(SqliteConnection connection)
    {
        // В часовой таблице есть все, кто есть в подробных: она хранится дольше
        connection.Run("DELETE FROM process WHERE id NOT IN (SELECT p FROM sample_1h)");
        connection.Run("DELETE FROM program WHERE id NOT IN (SELECT program FROM usage_15m)");
    }

    /// <summary>
    /// Файл подходит к пределу: удаляет замеры за самую старую двадцатую часть срока. Не хватило: остальное в следующий раз,
    /// чтобы не держать запись долго. Время работы программ, действия и события не трогает: они занимают мало,
    /// а терять их жальче.
    /// </summary>
    /// <param name="isFull">Запись уже не поместилась: удалить надо в любом случае.</param>
    public static void FreeSpace(SqliteConnection connection, long maxBytes, bool isFull = false)
    {
        if (!isFull && UsedBytes(connection) < maxBytes / 10 * 9)
            return;

        foreach (var tier in Tier.All)
        {
            if (connection.Number($"SELECT min(t) FROM {tier.Table}") is not { } first
                || connection.Number($"SELECT max(t) FROM {tier.Table}") is not { } last)
            {
                continue;
            }

            connection.Run($"DELETE FROM {tier.Table} WHERE t <= $t AND t < $last", ("$t", first + ((last - first) / 20)), ("$last", last));
        }
    }

    private static long UsedBytes(SqliteConnection connection) =>
        (Pragma(connection, "page_count") - Pragma(connection, "freelist_count")) * Pragma(connection, "page_size");

    private static long Pragma(SqliteConnection connection, string name) => connection.Number($"PRAGMA {name}") ?? 0;
}
