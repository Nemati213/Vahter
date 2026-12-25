namespace Vahter.Storage;

/// <summary>Перевод времени и объёмов в то, что лежит в файле.</summary>
internal static class Units
{
    public const long SecondsInQuarter = 15 * 60;

    public static long ToSecond(DateTime utc) => (utc.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;

    public static DateTime FromSecond(long second) => DateTime.UnixEpoch.AddSeconds(second);

    /// <summary>Байты в килобайты с округлением: мелочь по дороге из минут в часы не копится в ноль.</summary>
    public static long ToKilobytes(long bytes) => (bytes + 512) / 1024;

    public static long ToBytes(long kilobytes) => kilobytes * 1024;
}
