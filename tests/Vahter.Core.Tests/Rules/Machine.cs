using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

/// <summary>Часы, которые идут, только когда их двигает тест. Стенные и монотонные идут вместе.</summary>
internal sealed class RuleTime : TimeProvider
{
    private static readonly DateTime Start = new(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

    private long _now;

    public DateTime Now => Start.AddTicks(_now);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan time) => _now += time.Ticks;
}

/// <summary>Компьютер, где тест сам решает, кто сколько занял. Кадры идут по-настоящему: дерево, программы, правила.</summary>
internal sealed class Machine
    : IProcessMonitor, IFocusSource, IProcessDescriber, IProtectionPolicy, IRuleStore, IRuleLog, IScreenAttention, ISoundActivity, IProcessController,
        IProcessSnapshotSource, ISlowedStore
{
    public const string Editor = @"C:\Apps\Editor\editor.exe";

    private readonly List<ProcessSample> _processes = [];
    private readonly Dictionary<ProcessKey, string> _paths = [];
    private readonly Dictionary<ProcessKey, double> _loads = [];
    private readonly List<ProcessKey> _exited = [];
    private ProcessSnapshot? _previous;
    private long _idle;

    public event Action<MonitorFrame>? FrameReady;

    public event Action<Exception>? CaptureFailed
    {
        add { }
        remove { }
    }

    public event Action<FocusSample>? Observed;

    public RuleTime Time { get; } = new();

    public MonitorFrame? LastFrame { get; private set; }

    public RuleSet Rules { get; set; } = RuleSet.Default;

    public List<RuleTrigger> Log { get; } = [];

    /// <summary>Видит ли человек экран.</summary>
    public bool IsWatched { get; set; } = true;

    public bool IsScreenOn { get; set; } = true;

    /// <summary>У кого идёт звук. null: Windows не отвечает.</summary>
    public HashSet<int>? Sounding { get; set; } = [];

    /// <summary>У кого приоритет не обычный.</summary>
    public Dictionary<ProcessKey, ProcessPriority?> Priorities { get; } = [];

    /// <summary>Сколько процессора забирают те, кого в снимках не видно, в процентах.</summary>
    public double HiddenLoad { get; set; }

    /// <summary>Кого просили закрыть и по чьей команде.</summary>
    public List<(ProcessKey Root, ActionInitiator By, bool Confirmed)> Killed { get; } = [];

    /// <summary>Чем ответит закрытие. По умолчанию закрывает на самом деле.</summary>
    public Func<ProcessKey, TreeResult>? OnKill { get; set; }

    public PressureLevel Pressure { get; set; }

    /// <summary>О ком политика отвечает не «можно».</summary>
    public Dictionary<ProcessKey, ProtectionVerdict> Verdicts { get; } = [];

    public List<ProcessAction> Asked { get; } = [];

    /// <param name="age">Сколько процесс уже работает.</param>
    public ProcessKey Run(int pid, string path, double gigabytes, TimeSpan age, int parent = 0)
    {
        var key = new ProcessKey(pid, (Time.Now - age).ToFileTimeUtc());
        _paths[key] = path;

        // Так делает и Windows: пониженный приоритет родителя достаётся ребёнку
        var owner = _processes.Find(x => x.Key.Pid == parent)?.Key ?? _exited.Find(x => x.Pid == parent);
        if (PriorityOf(owner) is ProcessPriority.BelowNormal or ProcessPriority.Idle)
            Priorities[key] = PriorityOf(owner);
        _processes.Add(new ProcessSample
        {
            Key = key,
            ParentPid = parent,
            ImageName = path[(path.LastIndexOf('\\') + 1)..],
            PrivateBytes = Gigabytes(gigabytes),
            WorkingSetBytes = Gigabytes(gigabytes) / 2,
        });
        return key;
    }

    public void Resize(ProcessKey key, double gigabytes)
    {
        var i = _processes.FindIndex(x => x.Key == key);
        _processes[i] = _processes[i] with { PrivateBytes = Gigabytes(gigabytes), WorkingSetBytes = Gigabytes(gigabytes) / 2 };
    }

    /// <summary>С этого момента процесс забирает столько процессора, в процентах всей машины.</summary>
    public void Load(ProcessKey key, double percent) => _loads[key] = percent;

    public void Close(ProcessKey key)
    {
        _processes.RemoveAll(x => x.Key == key);
        _loads.Remove(key);
        _exited.Add(key);
    }

    public ProcessPriority? PriorityOf(ProcessKey key) => Priorities.GetValueOrDefault(key, ProcessPriority.Normal);

    public SlowKeeper CreateKeeper() => new(this, PriorityOf, this, this, "фон", Time);

    public void Focus(FocusSample sample) => Observed?.Invoke(sample);

    /// <summary>Идёт столько времени, кадр раз в пять секунд.</summary>
    public void Wait(TimeSpan time) => Wait(time, TimeSpan.FromSeconds(5));

    public void Wait(TimeSpan time, TimeSpan step)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += step)
        {
            Time.Advance(step);
            Show();
        }
    }

    public void Show()
    {
        Work();
        LastFrame = Frame();
        _previous = Snapshot();
        FrameReady?.Invoke(LastFrame);
    }

    /// <summary>Процессы работали с прошлого кадра: счётчики времени идут вперёд.</summary>
    private void Work()
    {
        if (_previous is null)
            return;

        var passed = Time.GetTimestamp() - _previous.Timestamp;
        for (var i = 0; i < _processes.Count; i++)
        {
            var used = (long)(passed * _loads.GetValueOrDefault(_processes[i].Key) / 100);
            _processes[i] = _processes[i] with { UserTime = _processes[i].UserTime + used };
        }

        _idle += (long)(passed * Math.Max(0, 100 - _loads.Values.Sum() - HiddenLoad) / 100);
    }

    private ProcessSnapshot Snapshot() => new(Time.Now, Time.GetTimestamp(), [.. _processes]) { IdleTime = _idle };

    public MonitorFrame Frame()
    {
        var tree = new ProcessTreeBuilder(Time, 1).Build(_previous, Snapshot());
        return new MonitorFrame(
            Time.Now,
            tree,
            new ProgramAggregator(PathOf).Aggregate(tree),
            new MemoryStatus(100, 50, 50, 100),
            new MemoryPressure(Pressure, PressureLevel.Normal, []));
    }

    public IReadOnlyList<WatchedProgram> Programs() => WatchedProgram.From(Frame().Programs, PathOf);

    public string? PathOf(ProcessKey key) => _paths.GetValueOrDefault(key);

    public static long Gigabytes(double count) => (long)(count * (1L << 30));

    public static LimitRule Limit(string path, double gigabytes, double minutes, bool isOn = true, RuleReaction reaction = RuleReaction.Record) =>
        new(ProgramIdentity.FromPath(path)!, Gigabytes(gigabytes), TimeSpan.FromMinutes(minutes), isOn, reaction);

    public static CpuRule Cpu(string path, double percent, double minutes, bool isOn = true, RuleReaction reaction = RuleReaction.Record) =>
        new(ProgramIdentity.FromPath(path)!, percent, TimeSpan.FromMinutes(minutes), isOn, reaction);

    public static BanRule Ban(string path, bool isOn = true) => new(ProgramIdentity.FromPath(path)!, isOn);

    public ProcessDescription Describe(ProcessKey key) => new() { ImagePath = PathOf(key) };

    public void Forget(IReadOnlyCollection<ProcessKey> exited)
    {
    }

    public ProtectionVerdict Check(ProcessKey key, ProcessAction action)
    {
        Asked.Add(action);
        return Verdicts.GetValueOrDefault(key, ProtectionVerdict.Allow);
    }

    RuleSet IRuleStore.Get() => Rules;

    /// <summary>Диск не принимает запись.</summary>
    public bool IsDiskFull { get; set; }

    public bool TrySet(RuleSet rules)
    {
        if (!IsDiskFull)
            Rules = rules;
        return !IsDiskFull;
    }

    public bool TryUpdate(Func<RuleSet, RuleSet> change) => TrySet(change(Rules));

    public bool CanSeeWarning() => IsWatched;

    public bool IsScreenVisible() => IsScreenOn;

    public IReadOnlySet<int>? GetProcessIds() => Sounding;

    public TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false)
    {
        Killed.Add((root, by, confirmed));
        if (OnKill is { } answer)
            return answer(root);

        Close(root);
        return new TreeResult(ActionResult.Done, []);
    }

    public ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false) => throw new NotSupportedException();

    public TreePlan PlanKillTree(ProcessKey root) => throw new NotSupportedException();

    public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false) => throw new NotSupportedException();

    public ActionResult Resume(ProcessKey key, ActionInitiator by) => throw new NotSupportedException();

    /// <summary>Кому, какой и по чьей команде меняли приоритет.</summary>
    public List<(int Pid, ProcessPriority Priority, ActionInitiator By)> PriorityCalls { get; } = [];

    /// <summary>Кому Windows или политика приоритет не меняет.</summary>
    public Dictionary<ProcessKey, ActionResult> PriorityAnswers { get; } = [];

    public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false)
    {
        PriorityCalls.Add((key.Pid, priority, by));
        if (PriorityAnswers.TryGetValue(key, out var answer))
            return answer;
        if (!_processes.Exists(x => x.Key == key))
            return ActionResult.AlreadyExited;

        Priorities[key] = priority;
        return ActionResult.Done;
    }

    public ProcessSnapshot Capture()
    {
        OnCapture?.Invoke();
        return Snapshot();
    }

    /// <summary>Что случилось как раз перед снимком.</summary>
    public Action? OnCapture { get; set; }

    /// <summary>Кому понизили приоритет, как на диске.</summary>
    public IReadOnlyList<SlowedProcess>? Slowed { get; set; } = [];

    IReadOnlyList<SlowedProcess>? ISlowedStore.Get() => Slowed;

    bool ISlowedStore.TrySet(IReadOnlyCollection<SlowedProcess> processes)
    {
        if (!IsDiskFull)
            Slowed = [.. processes];
        return !IsDiskFull;
    }

    public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false) => throw new NotSupportedException();

    /// <summary>Режим процессов. Кого здесь нет, за того решает Windows.</summary>
    public Dictionary<ProcessKey, SpeedMode> Speeds { get; } = [];

    /// <summary>Кому, какой и по чьей команде меняли режим.</summary>
    public List<(int Pid, SpeedMode Mode, ActionInitiator By)> SpeedCalls { get; } = [];

    /// <summary>Кому Windows или политика режим не меняет.</summary>
    public Dictionary<ProcessKey, ActionResult> SpeedAnswers { get; } = [];

    public SpeedMode? SpeedOf(ProcessKey key) => Speeds.GetValueOrDefault(key);

    public ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false)
    {
        SpeedCalls.Add((key.Pid, mode, by));
        if (SpeedAnswers.TryGetValue(key, out var answer))
            return answer;

        Speeds[key] = mode;
        return ActionResult.Done;
    }

    public void Write(RuleTrigger trigger)
    {
        lock (Log)
            Log.Add(trigger);
    }

    public IReadOnlyList<RuleTrigger> ReadRecent(int count) => [.. Log.AsEnumerable().Reverse().Take(count)];

    public void Start()
    {
    }

    public void Start(TimeSpan interval)
    {
    }

    public void SetInterval(TimeSpan interval)
    {
    }

    /// <summary>Сколько раз просили кадр раньше срока.</summary>
    public int Refreshes { get; private set; }

    public void RequestRefresh() => Refreshes++;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
