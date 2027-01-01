using Microsoft.Win32;
using Vahter.Core.Startup;
using Vahter.Core.Usage;
using Windows.Win32;

namespace Vahter.Native.Startup;

/// <summary>Приложения из Магазина. Что запускать, описано в самом пакете, а включено ли оно, помнит реестр.</summary>
internal static class StoreApps
{
    private const string AppModel = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";
    private const string States = AppModel + "SystemAppData";
    private const string Packages = AppModel + @"Repository\Packages";
    private const string StateValue = "State";
    private const string Reference = "ms-resource:";

    // StartupTaskState: включено человеком или самой программой и включено политикой
    private const int Enabled = 2;
    private const int EnabledByPolicy = 4;

    /// <remarks>Перебирать описания всех пакетов долго, поэтому читаем только те, о чьей автозагрузке Windows уже знает.</remarks>
    public static IReadOnlyList<StartupEntry> Read(RegistryKey user)
    {
        using var states = user.OpenSubKey(States);
        using var packages = user.OpenSubKey(Packages);
        if (states is null || packages is null)
            return [];

        var byFamily = packages.GetSubKeyNames().ToLookup(FamilyOf, StringComparer.OrdinalIgnoreCase);
        var entries = new List<StartupEntry>();
        foreach (var family in states.GetSubKeyNames())
        {
            using var app = states.OpenSubKey(family);
            var known = app is null ? [] : ReadStates(app);
            if (known.Count > 0)
                entries.AddRange(byFamily[family].SelectMany(package => ReadPackage(packages, package, family, known)));
        }

        return entries;
    }

    private static Dictionary<string, int> ReadStates(RegistryKey app)
    {
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in app.GetSubKeyNames())
        {
            using var key = app.OpenSubKey(task);
            if (key?.GetValue(StateValue) is int state)
                known[task] = state;
        }

        return known;
    }

    private static IEnumerable<StartupEntry> ReadPackage(RegistryKey packages, string package, string family, Dictionary<string, int> known)
    {
        using var key = packages.OpenSubKey(package);
        if (key?.GetValue("PackageRootFolder") is not string folder || ReadManifest(folder) is not { } manifest)
            yield break;

        foreach (var startup in StoreStartup.Parse(manifest))
        {
            // Запись от прежней версии осталась, а нынешняя в автозагрузку уже не просится: сюда она не попадёт
            if (!known.TryGetValue(startup.TaskId, out var state))
                continue;

            var files = startup.Files.Select(file => Path.Combine(folder, file.Replace('/', '\\'))).ToList();
            yield return new StartupEntry
            {
                Place = StartupPlace.StoreApp,
                RawName = startup.TaskId,
                Location = family,
                Name = Translate(startup.Name, package) ?? Translate(key.GetValue("DisplayName") as string, package) ?? family.Split('_')[0],
                Command = files.Count > 0 ? files[0] : null,
                Path = files.Count > 0 ? files[0] : null,
                Company = files.Count > 0 ? ProcessDescriber.ReadFile(files[0]).CompanyName : null,
                IsOn = state is Enabled or EnabledByPolicy,
                ProgramKeys = [.. files.Select(file => ProgramIdentity.FromPath(file)?.Key).OfType<string>().Distinct(StringComparer.Ordinal)],
            };
        }
    }

    /// <returns>null, если это не само приложение, а, например, его картинки для другого масштаба.</returns>
    private static string? ReadManifest(string folder)
    {
        try
        {
            return File.ReadAllText(Path.Combine(folder, "AppxManifest.xml"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Имя_Версия_Платформа_Ресурсы_Издатель, а семейство это Имя_Издатель.</summary>
    private static string FamilyOf(string package)
    {
        var parts = package.Split('_');
        return $"{parts[0]}_{parts[^1]}";
    }

    /// <summary>Имя бывает ссылкой на перевод внутри пакета.</summary>
    /// <returns>null, если имени нет или перевод не нашёлся.</returns>
    private static string? Translate(string? name, string package)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (!name.StartsWith(Reference, StringComparison.OrdinalIgnoreCase))
            return name;

        // Полная ссылка начинается с //, а короткая называет только строку из общего списка
        var resource = name[Reference.Length..];
        var source = resource.StartsWith("//", StringComparison.Ordinal) ? name
            : resource.StartsWith('/') ? $"{Reference}//{package.Split('_')[0]}{resource}"
            : $"{Reference}//{package.Split('_')[0]}/resources/{resource}";
        Span<char> text = stackalloc char[512];
        text.Clear();
        return PInvoke.SHLoadIndirectString($"@{{{package}?{source}}}", text).Succeeded && text[0] != 0
            ? new string(text[..text.IndexOf('\0')])
            : null;
    }
}
