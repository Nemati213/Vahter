using System.Xml;
using System.Xml.Linq;

namespace Vahter.Core.Startup;

/// <summary>Автозагрузка приложения из Магазина, как её описал сам пакет.</summary>
/// <param name="TaskId">Имя записи: под ним Windows помнит, включена ли она.</param>
/// <param name="Name">Имя для человека. Бывает ссылкой на перевод вида ms-resource:...</param>
/// <param name="Files">Файлы внутри папки пакета: что запускается и само приложение.</param>
public sealed record StoreStartup(string TaskId, string? Name, IReadOnlyList<string> Files)
{
    /// <param name="manifest">AppxManifest.xml.</param>
    public static IReadOnlyList<StoreStartup> Parse(string manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        XDocument document;
        try
        {
            document = XDocument.Parse(manifest);
        }
        catch (XmlException)
        {
            return [];
        }

        var found = new List<StoreStartup>();
        foreach (var extension in document.Descendants().Where(x => x.Name.LocalName == "Extension" && Text(x, "Category") == "windows.startupTask"))
        {
            var application = extension.Ancestors().FirstOrDefault(x => x.Name.LocalName == "Application");
            string?[] files = [Text(extension, "Executable"), application is null ? null : Text(application, "Executable")];
            foreach (var task in extension.Elements().Where(x => x.Name.LocalName == "StartupTask"))
            {
                if (Text(task, "TaskId") is { } id)
                {
                    found.Add(new StoreStartup(
                        id, Text(task, "DisplayName"), [.. files.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)]));
                }
            }
        }

        return found;
    }

    private static string? Text(XElement element, string name) => element.Attribute(name)?.Value.Trim() is { Length: > 0 } text ? text : null;
}
