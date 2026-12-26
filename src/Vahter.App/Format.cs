using System.Globalization;
using Vahter.App.Resources;
using Vahter.Core.History;
using Vahter.Core.Tree;

namespace Vahter.App;

/// <summary>Числа так, как их пишут по-русски, при любом языке Windows.</summary>
public static class Format
{
    private const double Kilobyte = 1024;
    private const double Megabyte = Kilobyte * 1024;
    private const double Gigabyte = Megabyte * 1024;

    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public static string Text(string template, params object?[] args) => string.Format(Russian, template, args);

    public static string Cpu(ProcessMetrics metrics) =>
        metrics.HasRates ? Percent(metrics.CpuPercent) : Strings.UnknownValue;

    public static string Percent(double percent) => Text(Strings.UnitPercent, percent.ToString("0.#", Russian));

    public static string Bytes(long bytes)
    {
        if (bytes <= 0)
            return Text(Strings.UnitMegabytes, 0);
        if (bytes >= Gigabyte)
            return Text(Strings.UnitGigabytes, (bytes / Gigabyte).ToString("0.0", Russian));

        // Ноль рядом с работающим процессом выглядел бы ошибкой
        return Text(Strings.UnitMegabytes, Math.Max(0.1, bytes / Megabyte).ToString("0.0", Russian));
    }

    public static string Speed(ProcessMetrics metrics) => metrics.HasRates ? BytesPerSecond(metrics.IoBytesPerSecond) : Strings.UnknownValue;

    public static string BytesPerSecond(double speed) => speed switch
    {
        < 1 => "0",
        < Megabyte => Text(Strings.UnitKilobytesPerSecond, Math.Ceiling(speed / Kilobyte).ToString("0", Russian)),
        _ => Text(Strings.UnitMegabytesPerSecond, (speed / Megabyte).ToString("0.0", Russian)),
    };

    /// <summary>Подпись шкалы: числа там круглые, лишний ноль после запятой не нужен.</summary>
    public static string Axis(double value, LoadKind kind)
    {
        if (value <= 0)
            return "0";

        var (unit, template) = (kind, value) switch
        {
            (LoadKind.Cpu, _) => (1, Strings.UnitPercent),
            (LoadKind.Memory, >= Gigabyte) => (Gigabyte, Strings.UnitGigabytes),
            (LoadKind.Memory, _) => (Megabyte, Strings.UnitMegabytes),
            (_, >= Megabyte) => (Megabyte, Strings.UnitMegabytesPerSecond),
            _ => (Kilobyte, Strings.UnitKilobytesPerSecond),
        };
        return Text(template, (value / unit).ToString("0.##", Russian));
    }

    /// <summary>Полночь подписана датой, остальное часами.</summary>
    public static string AxisTime(DateTime local) =>
        local.TimeOfDay == TimeSpan.Zero ? local.ToString("d MMM", Russian) : Clock(local);

    public static string Clock(DateTime local) => local.ToString("HH:mm", Russian);

    /// <summary>Сегодняшнее время без даты.</summary>
    public static string Moment(DateTime local, DateTime now) =>
        local.Date == now.Date ? Clock(local) : Text(Strings.DateAndTime, local.ToString("d MMMM", Russian), Clock(local));

    public static string Period(DateTime from, DateTime to, DateTime now)
    {
        var day = from.Date == now.Date ? Strings.Today : from.ToString("d MMMM", Russian);
        return from.Date == to.Date
            ? Text(Strings.PeriodOneDay, day, Clock(from), Clock(to))
            : Text(Strings.PeriodSeveralDays, day, Clock(from), to.Date == now.Date ? Strings.Today : to.ToString("d MMMM", Russian), Clock(to));
    }

    public static string Date(DateOnly day) => day.ToString("d MMMM", Russian);

    public static string DayOfWeek(DateOnly day) => day.ToString("dddd", Russian);

    /// <summary>Время работы: секунды здесь лишние.</summary>
    public static string Minutes(TimeSpan time) => time.TotalMinutes switch
    {
        <= 0 => Text(Strings.UnitWholeMinutes, 0),
        < 1 => Strings.UnitUnderMinute,
        < 60 => Text(Strings.UnitWholeMinutes, time.Minutes),
        _ => Text(Strings.UnitHours, (int)time.TotalHours, time.Minutes),
    };

    public static string Duration(TimeSpan time) => time.TotalSeconds switch
    {
        < 60 => Text(Strings.UnitSeconds, time.TotalSeconds.ToString(time.TotalSeconds < 10 ? "0.0" : "0", Russian)),
        < 3600 => Text(Strings.UnitMinutes, time.Minutes, time.Seconds),
        _ => Text(Strings.UnitHours, (int)time.TotalHours, time.Minutes),
    };

    /// <summary>Вырезает середину: в пути важнее всего диск и конец с именем файла.</summary>
    public static string Shorten(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;

        var head = maxLength / 3;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - (maxLength - head - 1)));
    }

    public static string Processes(int count) => Count(count, Strings.ProcessesOne, Strings.ProcessesFew, Strings.ProcessesMany);

    /// <summary>Согласует слова с числом: 1 и 21, 2 и 34, 5 и 11. Число подставляется вместо {0}, <paramref name="rest"/> вместо {1}.</summary>
    public static string Count(int count, string one, string few, string many, string rest = "")
    {
        var lastTwo = count % 100;
        var template = (count % 10) switch
        {
            _ when lastTwo is >= 11 and <= 14 => many,
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };
        return Text(template, count, rest);
    }
}
