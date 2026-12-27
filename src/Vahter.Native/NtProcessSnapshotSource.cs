using System.ComponentModel;
using Vahter.Core.Processes;

namespace Vahter.Native;

/// <summary>Снимок всех процессов одним вызовом NtQuerySystemInformation.</summary>
public sealed unsafe class NtProcessSnapshotSource : IProcessSnapshotSource, IDisposable
{
    private const uint InitialSize = 1024 * 1024;

    // Между двумя попытками процессов может прибавиться
    private const uint Spare = 64 * 1024;
    private const int MaxAttempts = 16;
    private const int SystemPid = 4;

    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Func<uint, NativeBuffer> _allocate;
    private readonly uint _initialSize;

    // Берётся при первом снимке: источников несколько, а снимает постоянно только один
    private NativeBuffer? _buffer;
    private bool _disposed;

    // Имена прошлого кадра: без них каждую секунду создавались бы сотни одинаковых строк
    private Dictionary<ProcessKey, string> _names = [];
    private Dictionary<ProcessKey, string> _nextNames = [];

    public NtProcessSnapshotSource(TimeProvider time)
        : this(time, InitialSize, static size => new NativeBuffer(size))
    {
    }

    internal NtProcessSnapshotSource(TimeProvider time, uint initialSize, Func<uint, NativeBuffer> allocate)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _allocate = allocate;
        _initialSize = initialSize;
    }

    public ProcessSnapshot Capture()
    {
        // Замок нужен ради Dispose: буфер нельзя освободить посреди обхода
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var length = Query();
            var timestamp = _time.GetTimestamp();
            var capturedAt = _time.GetUtcNow().UtcDateTime;
            var processes = Parse(length, out var idleTime);
            return new ProcessSnapshot(capturedAt, timestamp, processes) { IdleTime = idleTime };
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _buffer?.Dispose();
        }
    }

    private uint Query()
    {
        _buffer ??= _allocate(_initialSize);
        for (var attempt = 0; ; attempt++)
        {
            uint needed = 0;
            var status = Nt.NtQuerySystemInformation(
                Nt.SystemProcessInformationClass, _buffer.Pointer, _buffer.Size, &needed);
            if (status >= 0)
                return Math.Min(needed, _buffer.Size);

            if (status != Nt.StatusInfoLengthMismatch || attempt == MaxAttempts)
                throw new Win32Exception(Nt.RtlNtStatusToDosError(status));

            var size = checked(Math.Max(needed, _buffer.Size) + Spare);

            // Сначала новый: не дали памяти, значит старый цел и следующий снимок сработает
            var larger = _allocate(size);
            _buffer.Dispose();
            _buffer = larger;
        }
    }

    private List<ProcessSample> Parse(uint length, out long? idleTime)
    {
        idleTime = null;
        var samples = new List<ProcessSample>(_names.Count + 16);
        _nextNames.Clear();

        var start = _buffer!.Pointer;
        for (uint offset = 0; ;)
        {
            if (length - offset < (uint)sizeof(SystemProcessInformation))
                throw Corrupted();

            var process = (SystemProcessInformation*)(start + offset);
            var threadBytes = (ulong)process->NumberOfThreads * (uint)sizeof(SystemThreadInformation);
            if (threadBytes > length - offset - (uint)sizeof(SystemProcessInformation))
                throw Corrupted();

            // Бездействие система показывает как процесс с PID 0: его время это простой всех ядер
            if (process->UniqueProcessId != 0)
                samples.Add(ToSample(process, start, length));
            else
                idleTime = process->KernelTime;

            var next = process->NextEntryOffset;
            if (next == 0)
                break;
            if (next < (uint)sizeof(SystemProcessInformation) || next > length - offset)
                throw Corrupted();
            offset += next;
        }

        (_names, _nextNames) = (_nextNames, _names);
        return samples;
    }

    private ProcessSample ToSample(SystemProcessInformation* process, byte* start, uint length)
    {
        var key = new ProcessKey((int)process->UniqueProcessId, process->CreateTime);
        if (!_names.TryGetValue(key, out var name))
            name = key.Pid == SystemPid ? "System" : ReadName(process->ImageName, start, length);
        _nextNames[key] = name;

        var suspended = CountSuspendedThreads(process);
        return new ProcessSample
        {
            Key = key,
            ParentPid = (int)process->InheritedFromUniqueProcessId,
            ImageName = name,
            SessionId = (int)process->SessionId,
            KernelTime = process->KernelTime,
            UserTime = process->UserTime,
            PrivateBytes = process->PrivatePageCount,
            WorkingSetBytes = process->WorkingSetSize,
            ReadBytes = process->ReadTransferCount,
            WriteBytes = process->WriteTransferCount,
            ThreadCount = (int)process->NumberOfThreads,
            HandleCount = (int)process->HandleCount,
            SuspendedThreadCount = suspended,

            // Процесс совсем без потоков (Secure System) не заморожен
            IsSuspended = suspended > 0 && suspended == process->NumberOfThreads,
        };
    }

    private static string ReadName(UnicodeString name, byte* start, uint length)
    {
        // Строка лежит в этом же буфере. Указатель наружу означал бы, что раскладка разобрана неверно
        var text = (byte*)name.Buffer;
        if (name.Length == 0 || text < start || text > start + length || name.Length > start + length - text)
            return string.Empty;

        return new string(name.Buffer, 0, name.Length / sizeof(char));
    }

    private static int CountSuspendedThreads(SystemProcessInformation* process)
    {
        var count = 0;
        var threads = new ReadOnlySpan<SystemThreadInformation>(process + 1, (int)process->NumberOfThreads);
        foreach (ref readonly var thread in threads)
        {
            if (thread.ThreadState == SystemThreadInformation.StateWaiting
                && thread.WaitReason == SystemThreadInformation.WaitReasonSuspended)
            {
                count++;
            }
        }

        return count;
    }

    private static InvalidDataException Corrupted() => new("Снимок процессов не разобран: запись выходит за буфер");
}
