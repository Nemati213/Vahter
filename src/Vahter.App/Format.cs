using System.Globalization;
using Vahter.App.Resources;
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
        metrics.HasRates ? Text(Strings.UnitPercent, metrics.CpuPercent.ToString("0.#", Russian)) : Strings.UnknownValue;

    public static string Bytes(long bytes)
    {
        if (bytes <= 0)
            return Text(Strings.UnitMegabytes, 0);
        if (bytes >= Gigabyte)
            return Text(Strings.UnitGigabytes, (bytes / Gigabyte).ToString("0.0", Russian));

        // Ноль рядом с работающим процессом выглядел бы ошибкой
        return Text(Strings.UnitMegabytes, Math.Max(0.1, bytes / Megabyte).ToString("0.0", Russian));
    }

    public static string Speed(ProcessMetrics metrics)
    {
        if (!metrics.HasRates)
            return Strings.UnknownValue;

        var speed = metrics.IoBytesPerSecond;
        return speed switch
        {
            < 1 => "0",
            < Megabyte => Text(Strings.UnitKilobytesPerSecond, Math.Ceiling(speed / Kilobyte).ToString("0", Russian)),
            _ => Text(Strings.UnitMegabytesPerSecond, (speed / Megabyte).ToString("0.0", Russian)),
        };
    }

    /// <summary>Вырезает середину: в пути важнее всего диск и конец с именем файла.</summary>
    public static string Shorten(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;

        var head = maxLength / 3;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - (maxLength - head - 1)));
    }

    public static string Processes(int count) => Count(count, Strings.ProcessesOne, Strings.ProcessesFew, Strings.ProcessesMany);

    /// <summary>Согласует слова с числом: 1 и 21, 2 и 34, 5 и 11. Число подставляется вместо {0}.</summary>
    public static string Count(int count, string one, string few, string many)
    {
        var lastTwo = count % 100;
        var template = (count % 10) switch
        {
            _ when lastTwo is >= 11 and <= 14 => many,
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };
        return Text(template, count);
    }
}
