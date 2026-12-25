using System.Text;
using Vahter.Core.Processes;
using Vahter.Native.Events;

namespace Vahter.Native.Tests.Events;

public sealed class KernelProcessEventsTests
{
    private const string Image = @"\Device\HarddiskVolume3\Программы\app.exe";

    private static readonly DateTime Started = new(2026, 12, 25, 10, 0, 0, 123, DateTimeKind.Utc);
    private static readonly DateTime Exited = Started.AddTicks(7_654_321);
    private static readonly ProcessKey Key = new(0x1234, Started.ToFileTimeUtc());

    public static TheoryData<int, byte[]> Starts() => new()
    {
        { 0, Bytes(Key.Pid, Key.CreateTime, 77, 2, Image) },
        { 1, Bytes(Key.Pid, Key.CreateTime, 77, 2, 0, Image) },
        { 2, Bytes(Key.Pid, Key.CreateTime, 77, 2, 0, Image, 5, 6, "", "") },
        { 3, Bytes(Key.Pid, 900L, Key.CreateTime, 77, 800L, 2, 0, 1, 1, Sid(1), Image, 5, 6, "", "") },
        { 4, Bytes(Key.Pid, 900L, Key.CreateTime, 77, 800L, 2, 0, 1, 1, Sid(5), Image, 5, 6, "", "", 7) },
        { 9, Bytes(Key.Pid, 900L, Key.CreateTime, 77, 800L, 2, 0, 1, 1, Sid(1), Image, 5, 6, "", "", 7, 8L, "ещё") },
    };

    public static TheoryData<int, byte[]> Stops() => new()
    {
        { 0, Bytes(Key.Pid, Key.CreateTime, Exited.ToFileTimeUtc(), -5, 1, 2) },
        { 1, Bytes(Key.Pid, Key.CreateTime, Exited.ToFileTimeUtc(), -5, 1, 2) },
        { 2, Bytes(Key.Pid, 900L, Key.CreateTime, Exited.ToFileTimeUtc(), -5, 1, 2) },
        { 8, Bytes(Key.Pid, 900L, Key.CreateTime, Exited.ToFileTimeUtc(), -5, 1, 2) },
    };

    [Theory]
    [MemberData(nameof(Starts))]
    public void Start_of_every_version_is_read(int version, byte[] data) =>
        Assert.Equal(new KernelProcessStart(Key, 77, 2, Image), KernelProcessEvents.ReadStart(version, data));

    [Theory]
    [MemberData(nameof(Stops))]
    public void Stop_of_every_version_is_read(int version, byte[] data)
    {
        var exited = KernelProcessEvents.ReadStop(version, data);

        Assert.Equal(Key, exited?.Key);
        Assert.Equal(Exited, exited?.AtUtc);
        Assert.Equal(DateTimeKind.Utc, exited?.AtUtc.Kind);
        Assert.Equal(-5, exited?.ExitCode);
    }

    [Fact]
    public void Cut_event_is_refused_and_not_guessed()
    {
        foreach (var (version, data) in Starts().Select(x => x.Data))
        {
            var end = data.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Image)) + ((Image.Length + 1) * 2);
            for (var length = 0; length < end; length++)
                Assert.Null(KernelProcessEvents.ReadStart(version, data.AsSpan(0, length)));
        }

        foreach (var (version, data) in Stops().Select(x => x.Data))
        {
            for (var length = 0; length < data.Length - 8; length++)
                Assert.Null(KernelProcessEvents.ReadStop(version, data.AsSpan(0, length)));
        }
    }

    [Fact]
    public void Impossible_time_is_refused()
    {
        foreach (var time in (long[])[-1, long.MaxValue])
        {
            Assert.Null(KernelProcessEvents.ReadStart(0, Bytes(1, time, 1, 1, Image)));
            Assert.Null(KernelProcessEvents.ReadStop(0, Bytes(1, time, Key.CreateTime, 0)));
            Assert.Null(KernelProcessEvents.ReadStop(0, Bytes(1, Key.CreateTime, time, 0)));
        }
    }

    internal static byte[] Bytes(params object[] fields)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        foreach (var field in fields)
        {
            switch (field)
            {
                case int x: writer.Write(x); break;
                case long x: writer.Write(x); break;
                case byte[] x: writer.Write(x); break;
                case string x: writer.Write(Encoding.Unicode.GetBytes(x + '\0')); break;
                default: throw new ArgumentException($"Поле {field}", nameof(fields));
            }
        }

        return stream.ToArray();
    }

    private static byte[] Sid(byte parts) => [1, parts, 0, 0, 0, 0, 0, 16, .. Enumerable.Repeat((byte)0x20, 4 * parts)];
}
