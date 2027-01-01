using System.Runtime.InteropServices;
using Vahter.Core.Startup;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;

namespace Vahter.Native.Startup;

/// <summary>Папка «Автозагрузка» в меню «Пуск».</summary>
internal static class StartupFolder
{
    private const string ShortcutExtension = ".lnk";

    public static IReadOnlyList<StartupEntry> Read(StartupPlace place, string folder, StartupDecisions decisions)
    {
        if (!Directory.Exists(folder))
            return [];

        var files = Directory.GetFiles(folder)
            .Where(file => !Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (files.Count == 0)
            return [];

        return InShellThread(() => files.ConvertAll(file => Read(place, folder, file, decisions)));
    }

    private static StartupEntry Read(StartupPlace place, string folder, string file, StartupDecisions decisions)
    {
        var name = Path.GetFileName(file);
        var target = name.EndsWith(ShortcutExtension, StringComparison.OrdinalIgnoreCase) ? ReadShortcut(file) : new StartupCommand(file, "");
        var entry = new StartupEntry
        {
            Place = place,
            RawName = name,
            Location = folder,
            Name = Path.GetFileNameWithoutExtension(name),
            Command = target is { Path.Length: > 0 } ? $"\"{target.Value.Path}\" {target.Value.Arguments}".TrimEnd() : null,
            IsOn = decisions.IsOn(place, is32: false, name),
        };
        return target is { } command ? StartupFiles.Describe(entry, command, canRename: false) : entry;
    }

    /// <summary>Куда ведёт ярлык. Пропавший файл Windows не ищет и ничего не спрашивает.</summary>
    /// <returns>null, если это ярлык не на файл или прочитать его нельзя.</returns>
    private static unsafe StartupCommand? ReadShortcut(string file)
    {
        const int MaxPath = 32767;
        try
        {
            var link = (IShellLinkW)new ShellLink();
            fixed (char* source = file)
                ((IPersistFile)link).Load(source, STGM.STGM_READ);
            var buffer = new char[MaxPath];
            string path, arguments;
            fixed (char* text = buffer)
            {
                link.GetPath(text, MaxPath, null, 0);
                path = new string(text);
                link.GetArguments(text, MaxPath);
                arguments = new string(text);
            }

            return path.Length == 0 ? null : new StartupCommand(StartupFiles.Expand(path), arguments);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>Ярлыками занимается проводник, а его части требуют отдельного потока STA.</summary>
    private static T InShellThread<T>(Func<T> read)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = read();
            }
#pragma warning disable CA1031 // Ошибку получит тот, кто спросил
            catch (Exception e)
#pragma warning restore CA1031
            {
                error = e;
            }
        })
        { IsBackground = true, Name = "Startup folder" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error is null ? result! : throw new InvalidOperationException("Папка автозагрузки не прочитана", error);
    }
}
