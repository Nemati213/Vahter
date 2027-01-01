namespace Vahter.Core.Protection;

/// <summary>Папки, куда обычный пользователь писать не может. Префикс C:\Windows\ сам по себе ничего не доказывает.</summary>
[Flags]
internal enum SystemLocation
{
    None = 0,

    /// <summary>Прямо в System32 или SysWOW64.</summary>
    System = 1,

    /// <summary>Прямо в папке Windows.</summary>
    Windows = 2,

    Servicing = 4,
    SystemApps = 8,

    /// <summary>Хранилище компонентов. Сюда же обновление переносит файлы работающих процессов.</summary>
    ComponentStore = 16,

    Defender = 32,
    StoreApps = 64,
}

internal sealed class SystemFolders
{
    private readonly string _windows;
    private readonly string _system32;
    private readonly string _sysWow64;
    private readonly string _servicing;
    private readonly string _systemApps;
    private readonly string _componentStore;
    private readonly string _storeApps;
    private readonly string[] _defender;
    private readonly string? _vahter;

    public SystemFolders(ProtectionContext context)
    {
        _windows = Require(context.WindowsDirectory);
        var programFiles = Require(context.ProgramFilesDirectory);
        var programData = Require(context.ProgramDataDirectory);

        _system32 = _windows + @"\System32";
        _sysWow64 = _windows + @"\SysWOW64";
        _servicing = _windows + @"\servicing";
        _systemApps = _windows + @"\SystemApps";
        _componentStore = _windows + @"\WinSxS";
        _storeApps = programFiles + @"\WindowsApps";
        _defender =
        [
            programFiles + @"\Windows Defender",
            programFiles + @"\Windows Defender Advanced Threat Protection",
            programData + @"\Microsoft\Windows Defender\Platform",
            _system32 + @"\SecurityHealth",
        ];
        _vahter = context.VahterDirectory is { } folder ? Require(folder) : null;
    }

    /// <summary>Лежит ли файл в папке самого Vahter.</summary>
    /// <param name="path">Путь после <see cref="ImagePath.Normalize"/>.</param>
    public bool IsVahter(string path) => _vahter is not null && Inside(path, _vahter);

    /// <summary>Лежит ли файл в папке Windows, на любой глубине.</summary>
    /// <param name="path">Путь после <see cref="ImagePath.Normalize"/>.</param>
    public bool IsWindows(string path) => Inside(path, _windows);

    /// <param name="path">Путь после <see cref="ImagePath.Normalize"/>.</param>
    public SystemLocation Locate(string path)
    {
        var folder = path[..path.LastIndexOf('\\')];

        if (Same(folder, _system32) || Same(folder, _sysWow64))
            return SystemLocation.System;
        if (Same(folder, _windows))
            return SystemLocation.Windows;
        if (Same(folder, _servicing))
            return SystemLocation.Servicing;
        if (Inside(path, _systemApps))
            return SystemLocation.SystemApps;
        if (Inside(path, _componentStore))
            return SystemLocation.ComponentStore;
        if (Inside(path, _storeApps))
            return SystemLocation.StoreApps;

        return Array.Exists(_defender, x => Inside(path, x)) ? SystemLocation.Defender : SystemLocation.None;
    }

    private static string Require(string folder) =>
        ImagePath.Normalize(folder) ?? throw new ArgumentException($"Не удалось разобрать папку «{folder}».", nameof(folder));

    private static bool Same(string folder, string expected) =>
        string.Equals(folder, expected, StringComparison.OrdinalIgnoreCase);

    // Косая черта после папки обязательна: рядом может лежать «Windows Defender 2»
    private static bool Inside(string path, string folder) =>
        path.Length > folder.Length
        && path[folder.Length] == '\\'
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
}
