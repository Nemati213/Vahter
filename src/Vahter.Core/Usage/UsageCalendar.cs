using Vahter.Core.History;

namespace Vahter.Core.Usage;

/// <summary>
/// Где начинаются день и неделя. День идёт с пяти утра, чтобы работа за полночь не делилась надвое,
/// неделя с понедельника. В день перевода часов бывает не 24 часа.
/// </summary>
public static class UsageCalendar
{
    /// <summary>Менять можно без пересчёта истории: она лежит четвертями часа.</summary>
    public const int DayStartHour = 5;

    /// <summary>Сколько дней хранится время работы программ.</summary>
    public const int KeptDays = 90;

    /// <summary>К какому дню относится это время. В три часа ночи это ещё вчера.</summary>
    public static DateOnly DayOf(DateTime utc, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        // Около перевода часов вычитание пяти часов ошибается на день, поэтому последнее слово за настоящими границами
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone).AddHours(-DayStartHour));
        if (utc < StartOf(day, zone))
            return day.AddDays(-1);

        return utc < StartOf(day.AddDays(1), zone) ? day : day.AddDays(1);
    }

    /// <summary>Понедельник той недели, в которую входит день.</summary>
    public static DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static TimeRange Day(DateOnly day, TimeZoneInfo zone) => Between(day, day.AddDays(1), zone);

    /// <param name="day">Любой день недели.</param>
    /// <param name="zone">Часовой пояс человека.</param>
    public static TimeRange Week(DateOnly day, TimeZoneInfo zone) => Between(WeekOf(day), WeekOf(day).AddDays(7), zone);

    private static TimeRange Between(DateOnly first, DateOnly next, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return new TimeRange(StartOf(first, zone), StartOf(next, zone));
    }

    private static DateTime StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(new TimeOnly(DayStartHour, 0));

        // Такого времени на часах не было: их как раз перевели вперёд
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(15);

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
