using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Vahter.Core.Startup;

/// <summary>Задача планировщика, которая срабатывает при входе или включении. Разбирает её описание в XML.</summary>
/// <param name="IsOn">Включён ли хоть один такой запуск. Сама задача при этом может быть выключена.</param>
/// <param name="Command">Что запускается, с переменными среды. null: не файл, а часть Windows или другой программы.</param>
/// <param name="Arguments">Параметры.</param>
public sealed partial record StartupTask(bool IsOn, string? Command, string Arguments)
{
    /// <param name="xml">Описание задачи.</param>
    /// <param name="accounts">Как может быть назван этот человек: SID, имя, имя с компьютером.</param>
    /// <returns>null, если при входе этого человека задача не запускается или описание не разобрать.</returns>
    public static StartupTask? Parse(string xml, IReadOnlyCollection<string> accounts)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(accounts);

        // Таких задач меньшинство, а разбирать каждую дорого
        if (!xml.Contains("<LogonTrigger", StringComparison.Ordinal) && !xml.Contains("<BootTrigger", StringComparison.Ordinal))
            return null;

        XElement? root;
        try
        {
            root = XDocument.Parse(xml).Root;
        }
        catch (XmlException)
        {
            return null;
        }

        var triggers = Children(root, "Triggers")
            .Where(x => x.Name.LocalName is "LogonTrigger" or "BootTrigger")
            .Where(x => Text(x, "UserId") is not { } user || accounts.Contains(user, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (triggers.Count == 0)
            return null;

        var action = Children(root, "Actions").FirstOrDefault(x => x.Name.LocalName == "Exec");
        return new StartupTask(
            triggers.Exists(x => Text(x, "Enabled") is not "false" and not "0"),
            action is null ? null : Text(action, "Command"),
            action is null ? "" : Text(action, "Arguments") ?? "");
    }

    /// <summary>Имя без папки и без SID, который некоторые программы дописывают в конец.</summary>
    public static string NameOf(string taskPath)
    {
        ArgumentNullException.ThrowIfNull(taskPath);
        var name = taskPath[(taskPath.LastIndexOf('\\') + 1)..];
        var withoutSid = SidAtEnd().Replace(name, "");
        return withoutSid.Length > 0 ? withoutSid : name;
    }

    private static IEnumerable<XElement> Children(XElement? root, string name) =>
        root?.Elements().Where(x => x.Name.LocalName == name).Elements() ?? [];

    private static string? Text(XElement element, string name) =>
        element.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } text ? text : null;

    [GeneratedRegex(@"[-_ ]*S-1-\d+(-\d+)+$")]
    private static partial Regex SidAtEnd();
}
