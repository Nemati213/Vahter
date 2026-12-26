using Vahter.Core.History;

namespace Vahter.App.Charts;

/// <summary>Круглые числа для осей.</summary>
internal static class ChartScale
{
    private static readonly double[] Percents = [10, 20, 50, 100];

    private static readonly TimeSpan[] TimeSteps =
    [
        .. new[] { 1, 5, 10, 15, 30 }.Select(minutes => TimeSpan.FromMinutes(minutes)),
        .. new[] { 1, 2, 3, 4, 6, 12 }.Select(hours => TimeSpan.FromHours(hours)),
        .. new[] { 1, 2, 7, 14, 30 }.Select(days => TimeSpan.FromDays(days)),
    ];

    /// <summary>Верх шкалы. У тихого процесса он не ниже порога: иначе доли процента выглядели бы бедой.</summary>
    public static double Top(double highest, LoadKind kind)
    {
        if (kind == LoadKind.Cpu)
            return Percents.FirstOrDefault(top => top >= highest, 100);

        // 1, 1,5, 2, 3, 4, 6, 8...: и верх, и середина шкалы остаются круглыми
        double top = kind == LoadKind.Memory ? 16 << 20 : 128 << 10;
        for (var isPower = true; top < highest; isPower = !isPower)
            top *= isPower ? 1.5 : 4.0 / 3;
        return Math.Round(top);
    }

    /// <summary>Отметки времени на круглых часах и минутах местного времени.</summary>
    public static IReadOnlyList<DateTime> TimeTicks(TimeRange range, int maxCount, TimeZoneInfo zone)
    {
        var step = TimeSteps.FirstOrDefault(step => range.Duration / step <= maxCount, TimeSteps[^1]);
        var start = TimeZoneInfo.ConvertTimeFromUtc(range.FromUtc, zone).Date;
        var ticks = new List<DateTime>();
        for (var local = start; ; local += step)
        {
            // Час, который пропал при переводе часов
            if (zone.IsInvalidTime(local))
                continue;

            var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
            if (utc >= range.ToUtc)
                return ticks;
            if (utc >= range.FromUtc)
                ticks.Add(utc);
        }
    }
}
