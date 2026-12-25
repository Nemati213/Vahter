using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Native.Events;

/// <param name="ImageName">Путь вида \Device\HarddiskVolume3\..., а у процессов без файла просто имя.</param>
internal sealed record KernelProcessStart(ProcessKey Key, int ParentPid, int SessionId, string ImageName);

/// <summary>
/// Разбор событий Microsoft-Windows-Kernel-Process. Раскладка из манифеста Windows. Новые версии событий
/// дописывают поля в конец, поэтому незнакомая старшая версия читается как последняя знакомая.
/// </summary>
internal static class KernelProcessEvents
{
    public const ulong ProcessKeyword = 0x10;
    public const int StartId = 1;
    public const int StopId = 2;

    public static readonly Guid Provider = new("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");

    private static readonly long MaxFileTime = DateTime.MaxValue.ToFileTimeUtc();

    /// <returns>null, если событие обрезано или испорчено.</returns>
    public static KernelProcessStart? ReadStart(int version, ReadOnlySpan<byte> data)
    {
        // С версии 3 после PID и после PID родителя стоят номера процессов по 8 байт
        var (created, parent, session, image) = version switch
        {
            0 => (4, 12, 16, 20),
            1 or 2 => (4, 12, 16, 24),
            _ => (12, 20, 32, SkipSid(data, 48)),
        };

        if (image < 0 || image > data.Length)
            return null;

        var text = MemoryMarshal.Cast<byte, char>(data[image..]);
        var end = text.IndexOf('\0');
        return end < 0 || ReadKey(data, created) is not { } key
            ? null
            : new KernelProcessStart(
                key,
                BinaryPrimitives.ReadInt32LittleEndian(data[parent..]),
                BinaryPrimitives.ReadInt32LittleEndian(data[session..]),
                new string(text[..end]));
    }

    /// <returns>null, если событие обрезано или испорчено.</returns>
    public static ProcessExited? ReadStop(int version, ReadOnlySpan<byte> data)
    {
        var (created, exited, code) = version < 2 ? (4, 12, 20) : (12, 20, 28);
        if (data.Length < code + sizeof(int))
            return null;

        var exitTime = BinaryPrimitives.ReadInt64LittleEndian(data[exited..]);
        return !IsTime(exitTime) || ReadKey(data, created) is not { } key
            ? null
            : new ProcessExited(
                DateTime.FromFileTimeUtc(exitTime),
                key,
                BinaryPrimitives.ReadInt32LittleEndian(data[code..]));
    }

    private static ProcessKey? ReadKey(ReadOnlySpan<byte> data, int created)
    {
        var createTime = BinaryPrimitives.ReadInt64LittleEndian(data[created..]);
        return IsTime(createTime) ? new ProcessKey(BinaryPrimitives.ReadInt32LittleEndian(data), createTime) : null;
    }

    // Время за верхней границей уронило бы ProcessKey.StartedAtUtc
    private static bool IsTime(long fileTime) => fileTime >= 0 && fileTime <= MaxFileTime;

    /// <summary>SID занимает 8 байт и ещё по 4 на каждую часть, число частей лежит во втором байте.</summary>
    private static int SkipSid(ReadOnlySpan<byte> data, int start) =>
        data.Length < start + 2 ? -1 : start + 8 + (4 * data[start + 1]);
}
