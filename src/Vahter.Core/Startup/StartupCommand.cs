using Vahter.Core.Programs;
using Vahter.Core.Usage;

namespace Vahter.Core.Startup;

/// <summary>Команда из автозагрузки, разобранная на файл и параметры.</summary>
/// <param name="Path">Файл, как он записан. Пустая строка, если команда пустая.</param>
/// <param name="Arguments">Остальное.</param>
public readonly record struct StartupCommand(string Path, string Arguments)
{
    private const string Extension = ".exe";

    // Так запускаются программы с установщиком Squirrel, например Discord: сам Update.exe сразу закрывается
    private const string UpdaterName = "Update.exe";
    private const string UpdaterOption = "--processStart";

    private string FileName => Path[(Path.LastIndexOf('\\') + 1)..];

    /// <param name="command">Команда с уже подставленными переменными среды.</param>
    /// <param name="exists">Есть ли такой файл.</param>
    public static StartupCommand Parse(string command, Func<string, bool> exists)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(exists);

        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end < 0 ? new(text[1..], "") : new(text[1..end].Trim(), text[(end + 1)..].Trim());
        }

        // Без кавычек пробел бывает и в самом пути. Windows пробует по очереди всё более длинный путь, и мы так же
        for (var space = text.IndexOf(' '); space > 0; space = text.IndexOf(' ', space + 1))
        {
            if (FindFile(text[..space], exists) is { } file)
                return new(file, text[(space + 1)..].Trim());
        }

        if (FindFile(text, exists) is { } whole)
            return new(whole, "");

        // Файла нет, но куда он был записан, ещё видно
        var dot = text.IndexOf(Extension + " ", StringComparison.OrdinalIgnoreCase);
        if (dot > 0)
            return new(text[..(dot + Extension.Length)], text[(dot + Extension.Length)..].Trim());
        if (text.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            return new(text, "");

        var first = text.IndexOf(' ');
        return first < 0 ? new(text, "") : new(text[..first], text[(first + 1)..].Trim());
    }

    /// <summary>cmd, rundll32, node: что внутри, по файлу не понять.</summary>
    public bool IsShell => ProgramAggregator.IsShellOrRuntime(FileName);

    /// <summary>Имя файла ничего не говорит о программе: это оболочка или обновлятор, который запускает другую.</summary>
    public bool IsOnlyLauncher => IsShell || FindUpdated() is not null;

    /// <summary>По каким ключам узнать программу среди работающих.</summary>
    public IReadOnlyList<string> FindProgramKeys()
    {
        // Свежая версия лежит рядом с обновлятором в папке с номером, а сам номер в ключ не входит
        var path = FindUpdated() is { } updated ? $@"{Path[..^UpdaterName.Length]}app-1.0\{updated}" : Path;
        return path.Length == 0 || IsShell || ProgramIdentity.FromPath(path) is not { } program
            ? []
            : [program.Key];
    }

    private static string? FindFile(string path, Func<string, bool> exists) =>
        exists(path) ? path
        : !path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) && exists(path + Extension) ? path + Extension
        : null;

    /// <summary>Кого запустит обновлятор. null: это не он.</summary>
    private string? FindUpdated()
    {
        if (!FileName.Equals(UpdaterName, StringComparison.OrdinalIgnoreCase))
            return null;

        var words = Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var option = Array.FindIndex(words, word => word.Equals(UpdaterOption, StringComparison.OrdinalIgnoreCase));
        return option >= 0 && option + 1 < words.Length && words[option + 1].Trim('"') is { Length: > 0 } name && !name.Contains('\\')
            ? name
            : null;
    }
}
