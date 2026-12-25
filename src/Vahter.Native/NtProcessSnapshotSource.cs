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
    private NativeBuffer _buffer = new(InitialSize);
    private bool _disposed;

    // Имена прошлого кадра: без них каждую секунду создавались бы сотни одинаковых строк
    private Dictionary<ProcessKey, string> _names = [];
    private Dictionary<ProcessKey, string> _nextNames = [];

    public NtProcessSnapshotSource(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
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
            return new ProcessSnapshot(capturedAt, timestamp, Parse(length));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _buffer.Dispose();
        }
    }

    private uint Query()
    {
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
            _buffer.Dispose();
            _buffer = new NativeBuffer(size);
        }
    }

    private List<ProcessSample> Parse(uint length)
    {
        var samples = new List<ProcessSample>(_names.Count + 16);
        _nextNames.Clear();

        var start = _buffer.Pointer;
        for (uint offset = 0; ;)
        {
            if (length - offset < (uint)sizeof(SystemProcessInformation))
                throw Corrupted();

            var process = (SystemProcessInformation*)(start + offset);
            var threadBytes = (ulong)process->NumberOfThreads * (uint)sizeof(SystemThreadInformation);
            if (threadBytes > length - offset - (uint)sizeof(SystemProcessInformation))
                throw Corrupted();

            if (process->UniqueProcessId != 0)
                samples.Add(ToSample(process, start, length));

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
            IsSuspended = IsSuspended(process),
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

    private static bool IsSuspended(SystemProcessInformation* process)
    {
        // Процесс совсем без потоков (Secure System) не заморожен
        if (process->NumberOfThreads == 0)
            return false;

        var threads = new ReadOnlySpan<SystemThreadInformation>(process + 1, (int)process->NumberOfThreads);
        foreach (ref readonly var thread in threads)
        {
            if (thread.ThreadState != SystemThreadInformation.StateWaiting
                || thread.WaitReason != SystemThreadInformation.WaitReasonSuspended)
            {
                return false;
            }
        }

        return true;
    }

    private static InvalidDataException Corrupted() => new("Снимок процессов не разобран: запись выходит за буфер");
}
