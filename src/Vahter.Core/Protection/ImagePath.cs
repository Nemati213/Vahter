namespace Vahter.Core.Protection;

/// <summary>Приводит путь к одному виду, не обращаясь к диску.</summary>
internal static class ImagePath
{
    /// <summary>
    /// Возвращает null, если понять путь нельзя. Path.GetFullPath тут не годится: он может убрать
    /// пробелы и точки на концах, а «C:\Windows \System32» это чужая папка.
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var text = path.Replace('/', '\\');
        if (text.StartsWith(@"\\?\", StringComparison.Ordinal)
            || text.StartsWith(@"\\.\", StringComparison.Ordinal)
            || text.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            text = text[4..];
            if (text.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                text = @"\\" + text[4..];
        }

        int rootLength;
        if (text.Length > 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] == '\\')
            rootLength = 3;
        else if (text.StartsWith(@"\\", StringComparison.Ordinal))
            rootLength = 2;
        else
            return null;

        var parts = new List<string>();
        foreach (var segment in text[rootLength..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;

            if (segment == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }

            // Длинное имя знает только диск, а гадать, что скрыто за PROGRA~1, нельзя
            if (IsShortName(segment))
                return null;

            parts.Add(segment);
        }

        return parts.Count == 0 ? null : text[..rootLength] + string.Join('\\', parts);
    }

    /// <summary>Похоже на короткое имя 8.3: до восьми знаков с «~число» на конце и расширение до трёх.</summary>
    private static bool IsShortName(string segment)
    {
        var dot = segment.LastIndexOf('.');
        var name = dot < 0 ? segment : segment[..dot];
        var extensionLength = dot < 0 ? 0 : segment.Length - dot - 1;
        var tilde = name.LastIndexOf('~');

        return tilde > 0
            && tilde < name.Length - 1
            && name.Length <= 8
            && extensionLength <= 3
            && !name.Contains(' ')
            && name.AsSpan(tilde + 1).IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
