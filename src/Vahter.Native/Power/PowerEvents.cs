using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Vahter.Core.Usage;

namespace Vahter.Native.Power;

/// <summary>Какие записи журнала System говорят о сне и что в них написано.</summary>
internal static class PowerEvents
{
    private const string Power = "Microsoft-Windows-Kernel-Power";
    private const string Troubleshooter = "Microsoft-Windows-Power-Troubleshooter";
    private const string General = "Microsoft-Windows-Kernel-General";

    /// <summary>
    /// Kernel-Power 107 здесь нет намеренно: оно тоже значит «проснулся», но время в нём неверное, через секунды после
    /// засыпания. Kernel-General 12 бывает только при загрузке с нуля, после гибернации и быстрого запуска его нет.
    /// </summary>
    public const string Query =
        $"""
        *[System[(Provider[@Name='{Power}'] and (EventID=506 or EventID=507))
          or (Provider[@Name='{Troubleshooter}'] and EventID=1)
          or (Provider[@Name='{General}'] and (EventID=12 or EventID=13))]]
        """;

    /// <returns>null, если запись о другом или прочитать её не удалось.</returns>
    public static PowerEvent? Parse(string xml)
    {
        XElement root;
        try
        {
            root = XElement.Parse(xml);
        }
        catch (XmlException)
        {
            return null;
        }

        var ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        var provider = system?.Element(ns + "Provider")?.Attribute("Name")?.Value;
        var id = system?.Element(ns + "EventID")?.Value;
        if (ToTime(system?.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value) is not { } written)
            return null;

        return (provider, id) switch
        {
            (Power, "506") => new PowerEvent(PowerEventKind.StandbyEntered, written),
            (Power, "507") => new PowerEvent(PowerEventKind.StandbyLeft, written, written - ToDuration(Field("DurationInUs"))),
            (Troubleshooter, "1") when ToTime(Field("WakeTime")) is { } woke => new PowerEvent(PowerEventKind.Woke, woke, ToTime(Field("SleepTime"))),
            (General, "13") => new PowerEvent(PowerEventKind.ShutDown, ToTime(Field("StopTime")) ?? written),
            (General, "12") => new PowerEvent(PowerEventKind.Started, ToTime(Field("StartTime")) ?? written),
            _ => null,
        };

        string? Field(string name) => root.Element(ns + "EventData")?.Elements(ns + "Data")
            .FirstOrDefault(x => x.Attribute("Name")?.Value == name)?.Value;
    }

    private static DateTime? ToTime(string? text) =>
        DateTime.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
            ? time
            : null;

    private static TimeSpan? ToDuration(string? microseconds) =>
        long.TryParse(microseconds, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value < TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMicrosecond
            ? TimeSpan.FromTicks(value * TimeSpan.TicksPerMicrosecond)
            : null;
}
