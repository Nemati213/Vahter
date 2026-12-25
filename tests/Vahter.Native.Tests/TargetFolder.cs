namespace Vahter.Native.Tests;

/// <summary>
/// Временная папка с копиями подопытного под чужими именами. Так проверяется защита системных процессов:
/// <see cref="WindowsDirectory"/> выдаётся политике за папку Windows, а настоящие процессы никто не трогает.
/// </summary>
/// <remarks>Копии запускать через <see cref="TestTargetProcess.StartFile"/> и закрывать раньше папки.</remarks>
public sealed class TargetFolder : IDisposable
{
    public TargetFolder()
    {
        // Временная папка бывает записана коротким именем, а политика такие пути не принимает
        Root = ImagePaths.ToLongPath(Directory.CreateTempSubdirectory("Vahter.Tests.").FullName)!;
        Directory.CreateDirectory(WindowsDirectory);
    }

    public string Root { get; }

    public string WindowsDirectory => Path.Combine(Root, "Windows");

    /// <summary>Кладёт копию подопытного в папку внутри <see cref="Root"/>.</summary>
    /// <returns>Полный путь к exe.</returns>
    public string AddTarget(string folder, string exeName)
    {
        var target = Path.Combine(Root, folder);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "Vahter.TestTarget.*"))
        {
            // Переименовать можно только exe: он ищет рядом Vahter.TestTarget.dll
            var name = Path.GetExtension(file) == ".exe" ? exeName : Path.GetFileName(file);
            File.Copy(file, Path.Combine(target, name), overwrite: true);
        }

        return Path.Combine(target, exeName);
    }

    /// <summary>Делает с файлом то же, что обновление Windows с файлом работающего процесса.</summary>
    public void MoveLikeWindowsUpdate(string exePath)
    {
        var pending = Path.Combine(WindowsDirectory, "WinSxS", "Temp", "PendingDeletes");
        Directory.CreateDirectory(pending);
        File.Move(exePath, Path.Combine(pending, "305d4b6d2a5fdc01a80800000c264071." + Path.GetFileName(exePath)));
    }

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception e) when (attempt < 20 && e is (IOException or UnauthorizedAccessException))
            {
                // Файл только что закрытого процесса Windows отпускает не сразу
                Thread.Sleep(100);
            }
        }
    }
}
