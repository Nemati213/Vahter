using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Core.Tests.Actions;

/// <summary>Выдуманный компьютер: ни один настоящий процесс не участвует.</summary>
internal sealed class FakeMachine :
    IProcessSnapshotSource, IProcessInspector, IProcessAccess, IProtectionPolicy, IActionJournal, ISuspendedProcessStore
{
    private readonly List<FakeProcess> _alive = [];
    private readonly Dictionary<ProcessKey, SuspendedProcess> _frozen = [];

    public List<string> Log { get; } = [];

    public List<JournalEntry> Entries { get; } = [];

    public Dictionary<ProcessKey, ProtectionVerdict> Verdicts { get; } = [];

    public int Captures { get; private set; }

    public bool StoreFails { get; set; }

    public bool SnapshotFails { get; set; }

    public Action<FakeProcess>? Terminated { get; set; }

    /// <summary>Что случится, пока Vahter ждёт выхода закрытого.</summary>
    public Action<FakeProcess>? Waiting { get; set; }

    public ProcessController Controller(IProtectionPolicy? policy = null) =>
        new(policy ?? this, this, this, this, this, this, TimeProvider.System);

    public FakeProcess Add(int pid, long createTime, int parentPid = 0, string name = "app.exe", string? folder = null)
    {
        var process = new FakeProcess(this, new ProcessKey(pid, createTime), parentPid, name, folder ?? @"C:\Apps");
        _alive.Add(process);
        return process;
    }

    public void Exit(FakeProcess process) => _alive.Remove(process);

    public bool IsAlive(FakeProcess process) => _alive.Contains(process);

    public ProcessSnapshot Capture()
    {
        Captures++;
        if (SnapshotFails)
            throw new InvalidOperationException("Снимок не удался");

        var processes = _alive.ConvertAll(x => new ProcessSample
        {
            Key = x.Key,
            ParentPid = x.ParentPid,
            ImageName = x.Name,
            ThreadCount = FakeProcess.Threads,
            SuspendedThreadCount = x.SuspendedThreads,
            IsSuspended = x.SuspendedThreads == FakeProcess.Threads,
        });
        return new ProcessSnapshot(DateTime.UtcNow, Captures, processes);
    }

    public ProcessFacts? Inspect(ProcessKey key)
    {
        var process = _alive.Find(x => x.Key == key);
        return process is null
            ? null
            : new ProcessFacts
            {
                Key = key,
                ImageName = process.Name,
                ImagePath = process.Folder + '\\' + process.Name,
                IsCritical = false,
                IsProtected = false,
                SessionId = 1,
            };
    }

    public IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights)
    {
        Log.Add("open");
        return _alive.Find(x => x.Key == key);
    }

    public ProtectionVerdict Check(ProcessKey key, ProcessAction action)
    {
        Log.Add("policy");
        if (Inspect(key) is null)
            return ProtectionVerdict.Refuse(RefusalReason.Unknown);

        return Verdicts.TryGetValue(key, out var verdict) ? verdict : ProtectionVerdict.Allow;
    }

    public void Write(JournalEntry entry)
    {
        Log.Add("journal");
        Entries.Add(entry);
    }

    public IReadOnlyList<JournalEntry> ReadRecent(int count) => Entries;

    public IReadOnlyList<SuspendedProcess> GetAll() => [.. _frozen.Values];

    public SuspendedProcess? Find(ProcessKey key) => _frozen.GetValueOrDefault(key);

    public bool TrySet(SuspendedProcess process)
    {
        Log.Add("store");
        if (StoreFails)
            return false;

        _frozen[process.Key] = process;
        return true;
    }

    public void Remove(ProcessKey key) => _frozen.Remove(key);

    public void Prune(ProcessSnapshot snapshot)
    {
    }
}

internal sealed class FakeProcess(FakeMachine machine, ProcessKey key, int parentPid, string name, string folder) : IVerifiedProcess
{
    public const int Threads = 2;

    public ProcessKey Key => key;

    public int ParentPid => parentPid;

    public string Name => name;

    public string Folder => folder;

    public int SuspendCount { get; set; }

    /// <summary>В замороженный процесс добавили поток, и он работает.</summary>
    public bool HasLooseThread { get; set; }

    public int SuspendedThreads => SuspendCount == 0 ? 0 : HasLooseThread ? Threads - 1 : Threads;

    /// <summary>Windows его уже закрывает, но выйти он не может: ждёт драйвер.</summary>
    public bool IsStuck { get; set; }

    public int Disposed { get; private set; }

    /// <summary>Что ответит Windows вместо обычного успеха.</summary>
    public ActionResult? Answer { get; set; }

    /// <summary>Сколько действий пройдёт, прежде чем начнётся <see cref="Answer"/>.</summary>
    public int GoodCalls { get; set; }

    public ActionResult Terminate() => Do("kill", () =>
    {
        machine.Exit(this);
        machine.Terminated?.Invoke(this);
    });

    public bool WaitForExit(TimeSpan timeout)
    {
        machine.Log.Add("wait");
        machine.Waiting?.Invoke(this);
        if (IsStuck)
            Thread.Sleep(timeout);

        return !IsStuck;
    }

    public ActionResult Suspend() => Do("suspend", () => SuspendCount++);

    public ActionResult Resume() => Do("resume", () => SuspendCount--);

    public ActionResult SetPriority(ProcessPriority priority) => Do("priority", () => { });

    public ActionResult SetAffinity(ulong mask) => Do("affinity", () => { });

    public ActionResult SetSpeed(SpeedMode mode) => Do("speed", () => { });

    public SpeedMode? GetSpeed() => null;

    public ProcessPriority? GetPriority() => null;

    public AffinityInfo? GetAffinity() => null;

    public void Dispose() => Disposed++;

    private ActionResult Do(string what, Action change)
    {
        machine.Log.Add(what);
        if (Answer is { } answer && GoodCalls-- <= 0)
            return answer;

        change();
        return ActionResult.Done;
    }
}
