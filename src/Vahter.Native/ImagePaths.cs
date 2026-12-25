using System.Buffers;
using Microsoft.Win32.SafeHandles;
using Vahter.Core.Processes;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;

namespace Vahter.Native;

/// <summary>Путь к файлу процесса: по дескриптору или, если его не дали, просто по PID.</summary>
internal static unsafe class ImagePaths
{
    // Длиннее путей в Windows не бывает
    private const int MaxChars = 32767;
    private const int DriveRefreshMilliseconds = 10_000;
    private const string DevicePrefix = @"\Device\";
    private const string LocalDiskPrefix = @"\Device\HarddiskVolume";
    private const string LongPathPrefix = @"\\?\";
    private const string NetworkPrefix = @"\Device\Mup\";

    private static DriveTable s_drives = DriveTable.Read();

    /// <summary>Путь вида C:\..., null, если узнать нельзя или у процесса нет файла.</summary>
    public static string? FromHandle(SafeProcessHandle handle)
    {
        var buffer = ArrayPool<char>.Shared.Rent(MaxChars);
        try
        {
            var length = (uint)buffer.Length;
            fixed (char* text = buffer)
            {
                return PInvoke.QueryFullProcessImageName(
                    (HANDLE)handle.DangerousGetHandle(), PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, text, &length)
                    && length > 0
                    ? new string(text, 0, (int)length)
                    : null;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Путь, с которым процесс запущен. Нынешний может быть другим: обновление Windows переименовывает файл работающего процесса.
    /// null, если процесса уже нет или у него нет файла.
    /// </summary>
    public static string? AtStart(ProcessKey key)
    {
        // Пока дескриптор открыт, PID не достанется другому процессу
        var status = ProcessHandles.Open(key, 0, out var handle);
        using (handle)
        {
            return status != OpenStatus.Gone && TryQueryByPid(key.Pid, out var nativeName)
                ? ToLongPath(ToDosPath(nativeName))
                : null;
        }
    }

    /// <summary>
    /// Имя по PID, прав не требует. Обычно это путь \Device\..., но у процессов без файла просто имя,
    /// а у System пустая строка. Чей это PID, проверить нельзя.
    /// </summary>
    /// <returns>false, если такого PID нет.</returns>
    public static bool TryQueryByPid(int pid, out string? nativeName)
    {
        nativeName = null;
        var buffer = ArrayPool<char>.Shared.Rent(MaxChars);
        try
        {
            fixed (char* text = buffer)
            {
                var info = new SystemProcessIdInformation
                {
                    ProcessId = pid,
                    ImageName = new UnicodeString { MaximumLength = MaxChars * sizeof(char), Buffer = text },
                };
                var status = Nt.NtQuerySystemInformation(
                    Nt.SystemProcessIdInformationClass, &info, (uint)sizeof(SystemProcessIdInformation), null);
                if (status >= 0)
                    nativeName = new string(text, 0, info.ImageName.Length / sizeof(char));

                return status != Nt.StatusInvalidCid;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    /// <summary>Переводит \Device\HarddiskVolume3\... в C:\.... null, если у тома нет буквы или это не путь.</summary>
    public static string? ToDosPath(string? nativePath)
    {
        if (nativePath is null || !nativePath.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        if (nativePath.StartsWith(NetworkPrefix, StringComparison.OrdinalIgnoreCase))
            return string.Concat(@"\\", nativePath.AsSpan(NetworkPrefix.Length));

        var drives = Volatile.Read(ref s_drives);
        var path = drives.Translate(nativePath);
        if (path is null && Environment.TickCount64 - drives.ReadAt > DriveRefreshMilliseconds)
        {
            // Диск могли подключить уже после запуска
            drives = DriveTable.Read();
            Volatile.Write(ref s_drives, drives);
            path = drives.Translate(nativePath);
        }

        return path;
    }

    /// <summary>
    /// Раскрывает короткие имена 8.3 вроде PROGRA~1. Длинное имя знает только диск, поэтому сетевые пути не трогает:
    /// за ними пришлось бы идти в сеть. Не вышло: путь остаётся как был.
    /// </summary>
    public static string? ToLongPath(string? path)
    {
        if (path is null || !path.Contains('~') || !IsOnLocalDisk(path))
            return path;

        var buffer = ArrayPool<char>.Shared.Rent(MaxChars);
        try
        {
            // С префиксом Windows не меняет путь сама и не ограничивает его длину
            fixed (char* source = LongPathPrefix + path)
            fixed (char* text = buffer)
            {
                var length = (int)PInvoke.GetLongPathName(source, text, (uint)buffer.Length);
                return length > LongPathPrefix.Length && length < buffer.Length
                    ? new string(text, LongPathPrefix.Length, length - LongPathPrefix.Length)
                    : path;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    // Буква бывает и у сетевого диска, поэтому смотреть надо, что за ней стоит
    private static bool IsOnLocalDisk(string path) =>
        path.Length > 3
        && path[1] == ':'
        && path[2] == '\\'
        && QueryDevice(path[..2]) is { } device
        && device.StartsWith(LocalDiskPrefix, StringComparison.OrdinalIgnoreCase);

    private static string? QueryDevice(string drive)
    {
        const int Size = 1024;
        var target = stackalloc char[Size];
        fixed (char* name = drive)
            return PInvoke.QueryDosDevice(name, target, Size) != 0 ? new string(target) : null;
    }

    private sealed record DriveTable(long ReadAt, (string Drive, string Device)[] Drives)
    {
        public static DriveTable Read()
        {
            var drives = new List<(string, string)>();
            for (var letter = 'A'; letter <= 'Z'; letter++)
            {
                var drive = $"{letter}:";
                // У дисков subst вместо \Device\ стоит \??\: это псевдоним другого пути, он не нужен
                if (QueryDevice(drive) is { } device && device.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase))
                    drives.Add((drive, device));
            }

            return new DriveTable(Environment.TickCount64, [.. drives]);
        }

        public string? Translate(string nativePath)
        {
            foreach (var (drive, device) in Drives)
            {
                // Черта обязательна: иначе HarddiskVolume1 подойдёт к HarddiskVolume12
                if (nativePath.Length > device.Length
                    && nativePath[device.Length] == '\\'
                    && nativePath.StartsWith(device, StringComparison.OrdinalIgnoreCase))
                {
                    return string.Concat(drive, nativePath.AsSpan(device.Length));
                }
            }

            return null;
        }
    }
}
