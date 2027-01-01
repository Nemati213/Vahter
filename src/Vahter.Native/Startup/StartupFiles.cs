using Vahter.Core.Startup;

namespace Vahter.Native.Startup;

/// <summary>Что известно о файле из автозагрузки: на месте ли он, как называется и кто его сделал.</summary>
internal static class StartupFiles
{
    public static string Expand(string command) => Environment.ExpandEnvironmentVariables(command);

    /// <summary>В сеть не ходит: чтение оттуда может зависнуть.</summary>
    public static bool Exists(string path) => IsLocal(path) && File.Exists(path);

    /// <summary>Дополняет запись тем, что видно по её команде.</summary>
    /// <param name="entry">Запись с именем, которое дала ей сама Windows.</param>
    /// <param name="command">Разобранная команда.</param>
    /// <param name="canRename">Можно ли взять имя из самого файла. Иначе имя записи уже говорящее.</param>
    public static StartupEntry Describe(StartupEntry entry, StartupCommand command, bool canRename)
    {
        var path = FindInWindows(command.Path);
        if (!Path.IsPathFullyQualified(path))
            return entry;

        path = ImagePaths.ToLongPath(path)!;
        var file = ProcessDescriber.ReadFile(path);
        var full = command with { Path = path };
        return entry with
        {
            Name = canRename && !full.IsOnlyLauncher && file.ProductDescription is { } description ? description : entry.Name,
            Path = path,

            // Издатель cmd.exe это Microsoft, а написать в команду мог кто угодно
            Company = full.IsShell ? null : file.CompanyName,
            IsFileMissing = IsLocal(path) && !File.Exists(path),
            ProgramKeys = full.FindProgramKeys(),
        };
    }

    /// <summary>Файл бывает записан одним именем, например rundll32.exe: тогда он лежит в папке Windows.</summary>
    private static string FindInWindows(string path)
    {
        if (path.Length == 0 || path.Contains('\\') || path.Contains('/') || path.Contains(':'))
            return path;

        string[] folders = [Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows)];
        string[] names = Path.HasExtension(path) ? [path] : [path + ".exe"];
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder, name))).FirstOrDefault(File.Exists) ?? path;
    }

    private static bool IsLocal(string path) => !path.StartsWith(@"\\", StringComparison.Ordinal) && Path.IsPathFullyQualified(path);
}
