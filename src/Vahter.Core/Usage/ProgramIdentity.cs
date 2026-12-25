using System.Text.RegularExpressions;
using Vahter.Core.History;
using Vahter.Core.Protection;

namespace Vahter.Core.Usage;

/// <summary>
/// Какой программе принадлежит файл. Обновление меняет папку с номером версии, а программа остаётся той же,
/// поэтому номер в ключ не входит.
/// </summary>
public static partial class ProgramIdentity
{
    private const string StoreFolder = "WINDOWSAPPS";

    /// <summary>null, если полного пути нет: так бывает у процессов ядра и у тех, кто закрылся раньше, чем его успели узнать.</summary>
    public static UsageProgram? FromPath(string? imagePath)
    {
        // Короткое имя вроде PROGRA~1 разобрать нельзя, но для учёта времени сойдёт и такой путь
        var path = ImagePath.Normalize(imagePath) ?? imagePath?.Trim();
        if (path is null || !path.Contains('\\'))
            return null;

        return new UsageProgram(KeyOf(path), path[(path.LastIndexOf('\\') + 1)..], path);
    }

    private static string KeyOf(string path)
    {
        var parts = path.ToUpperInvariant().Split('\\');
        var store = Array.IndexOf(parts, StoreFolder);
        if (store >= 0 && store < parts.Length - 2 && FamilyName(parts[store + 1]) is { } family)
            return $@"{family}\{parts[^1]}";

        var version = Array.FindIndex(parts, 0, parts.Length - 1, static x => VersionNumber().IsMatch(x));
        return version < 0 ? string.Join('\\', parts) : string.Join('\\', [.. parts[..version], "*", parts[^1]]);
    }

    /// <summary>Папка пакета: Имя_Версия_Платформа_Ресурсы_Издатель. Без середины это одно и то же приложение.</summary>
    private static string? FamilyName(string folder)
    {
        var parts = folder.Split('_');
        return parts.Length == 5 && VersionNumber().IsMatch(parts[1]) ? $"{parts[0]}_{parts[4]}" : null;
    }

    [GeneratedRegex(@"[0-9]\.[0-9]")]
    private static partial Regex VersionNumber();
}
