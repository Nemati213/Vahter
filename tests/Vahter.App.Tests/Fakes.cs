using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Lists;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Ipc;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Startup;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.App.Tests;

/// <summary>Дерево для тестов. Настоящий сборщик живёт в Core и проверяется там.</summary>
internal static class Tree
{
    public static ProcessKey Key(int pid) => new(pid, 1000 + pid);

    /// <summary>Процесс из двух потоков, из них стоят <paramref name="suspendedThreads"/>.</summary>
    public static ProcessSample Frozen(int pid, string name, int suspendedThreads) => new()
    {
        Key = Key(pid),
        ParentPid = 0,
        ImageName = name,
        ThreadCount = 2,
        SuspendedThreadCount = suspendedThreads,
        IsSuspended = suspendedThreads == 2,
    };

    public static ProcessTree Of(ProcessSample sample)
    {
        var node = NewNode(sample, new ProcessMetrics(0, 0, 0, 0, HasRates: true));
        return NewTree([node], new Dictionary<ProcessKey, ProcessNode> { [node.Key] = node });
    }

    public static ProcessTree Of(params (int Pid, int Parent, string Name, int Megabytes)[] processes)
    {
        var byKey = new Dictionary<ProcessKey, ProcessNode>();
        var roots = new List<ProcessNode>();
        foreach (var (pid, parent, name, megabytes) in processes)
        {
            var own = new ProcessMetrics(megabytes / 10.0, 0, megabytes * 1048576L, megabytes * 1048576L, HasRates: true);
            var node = NewNode(new ProcessSample { Key = Key(pid), ParentPid = parent, ImageName = name }, own);
            byKey[node.Key] = node;
            if (!byKey.TryGetValue(Key(parent), out var parentNode))
            {
                SetParentState(node, parent == 0 ? ParentState.None : ParentState.Exited);
                roots.Add(node);
                continue;
            }

            Attach(parentNode, node);
            for (var up = parentNode; up is not null; up = up.Parent)
            {
                SetSubtree(up, up.Subtree + own);
                SetCount(up, up.SubtreeCount + 1);
            }
        }

        return NewTree(roots, byKey);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern ProcessNode NewNode(ProcessSample sample, ProcessMetrics own);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern ProcessTree NewTree(IReadOnlyList<ProcessNode> roots, IReadOnlyDictionary<ProcessKey, ProcessNode> byKey);

    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern void Attach(ProcessNode node, ProcessNode child);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ParentState")]
    private static extern void SetParentState(ProcessNode node, ParentState value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Subtree")]
    private static extern void SetSubtree(ProcessNode node, ProcessMetrics value);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SubtreeCount")]
    private static extern void SetCount(ProcessNode node, int value);
}

internal sealed class NoIcons : IIconLoader
{
    public void Load(string path, Action<ImageSource> ready)
    {
    }
}

internal sealed class FakeDialogs(bool answer) : IDialogs
{
    public List<Question> Asked { get; } = [];

    public List<string> ExitMessages { get; } = [];

    /// <summary>Что человек сделает с флажками, прежде чем ответить.</summary>
    public Action<CoresViewModel> OnCores { get; set; } = _ => { };

    public CoresViewModel? Cores { get; private set; }

    public Task<ExitAnswer> OnExit { get; set; } = Task.FromResult(ExitAnswer.Cancel);

    public Task<bool> ChooseCoresAsync(CoresViewModel cores)
    {
        Cores = cores;
        OnCores(cores);
        return Task.FromResult(answer);
    }

    public CloseAnswer OnClose { get; set; } = CloseAnswer.Hide;

    public int TrayExplained { get; private set; }

    public Task<CloseAnswer> ExplainTrayAsync()
    {
        TrayExplained++;
        return Task.FromResult(OnClose);
    }

    public Task<ExitAnswer> AskBeforeExitAsync(string message)
    {
        ExitMessages.Add(message);
        return OnExit;
    }

    public Task<bool> ConfirmAsync(Question question)
    {
        Asked.Add(question);
        return Task.FromResult(answer);
    }
}

/// <summary>Значок, которого никто не видит. По умолчанию его «не дают» поставить, и окно закрывается как обычно.</summary>
internal sealed class FakeTray : ITrayIcon
{
    public event Action? OpenRequested;

    public event Action? ExitRequested;

    public event Action? Vanished;

    public bool IsAvailable { get; set; }

    public bool IsShown { get; private set; }

    public int Attempts { get; private set; }

    public TrayTexts? Texts { get; private set; }

    public List<string> Notified { get; } = [];

    public bool TryShow(TrayTexts texts)
    {
        Attempts++;
        Texts = texts;
        return IsShown = IsAvailable;
    }

    public void Notify(string title, string text) => Notified.Add(text);

    public void Click() => OpenRequested?.Invoke();

    public void ChooseExit() => ExitRequested?.Invoke();

    public void Vanish()
    {
        IsShown = false;
        Vanished?.Invoke();
    }

    public void Dispose() => IsShown = false;
}

internal sealed class FakeAutostart : IAutostart
{
    public AutostartState State { get; set; }

    public bool IsRefused { get; set; }

    public List<bool> Asked { get; } = [];

    public AutostartState Read() => State;

    public bool TrySet(bool isOn)
    {
        Asked.Add(isOn);
        if (IsRefused)
            return false;
        State = isOn ? AutostartState.On : AutostartState.Off;
        return true;
    }
}

internal sealed class FakeSettings : IAppSettings
{
    public bool IsTrayExplained { get; set; }
}

/// <summary>Окно отмены, которого никто не видит.</summary>
internal sealed class FakeCloseWarning : ICloseWarningView
{
    public CloseWarning? Shown { get; private set; }

    public Action Cancel { get; private set; } = () => { };

    public void Show(CloseWarning warning, Action cancel) => (Shown, Cancel) = (warning, cancel);

    public void Hide() => Shown = null;
}

/// <summary>Правила и всё, что им нужно: хранилище, записи, активное окно, экран и политика.</summary>
internal sealed class FakeRules
    : IRuleStore, IRuleLog, IFocusSource, IProtectionPolicy, IScreenAttention, ISoundActivity, ISlowedStore, IProcessSnapshotSource
{
    private readonly List<RuleTrigger> _written = [];

    public event Action<FocusSample>? Observed;

    public RuleSet Rules { get; set; } = RuleSet.Default;

    /// <summary>Диск не принимает запись.</summary>
    public bool IsRefused { get; set; }

    public int Reads { get; private set; }

    public ProtectionVerdict Verdict { get; set; } = ProtectionVerdict.Allow;

    public RuleSet Get() => Rules;

    public bool TrySet(RuleSet rules)
    {
        if (!IsRefused)
            Rules = rules;
        return !IsRefused;
    }

    public bool TryUpdate(Func<RuleSet, RuleSet> change) => TrySet(change(Rules));

    public void Write(RuleTrigger trigger)
    {
        lock (_written)
            _written.Add(trigger);
    }

    public IReadOnlyList<RuleTrigger> ReadRecent(int count)
    {
        lock (_written)
        {
            Reads++;
            return [.. _written.AsEnumerable().Reverse().Take(count)];
        }
    }

    public void Focus(FocusSample sample) => Observed?.Invoke(sample);

    public void Start()
    {
    }

    public ProtectionVerdict Check(ProcessKey key, ProcessAction action) => Verdict;

    public bool CanSeeWarning() => true;

    public bool IsScreenVisible() => true;

    public IReadOnlySet<int>? GetProcessIds() => new HashSet<int>();

    IReadOnlyList<SlowedProcess>? ISlowedStore.Get() => [];

    bool ISlowedStore.TrySet(IReadOnlyCollection<SlowedProcess> processes) => true;

    ProcessSnapshot IProcessSnapshotSource.Capture() => new(DateTime.UnixEpoch, 0, []);
}

internal sealed class FakeStartup : IStartupSource
{
    public IReadOnlyList<StartupEntry> Entries { get; set; } = [];

    public IReadOnlyList<StartupPlace> Unread { get; set; } = [];

    public int Reads { get; private set; }

    public StartupReport Read()
    {
        Reads++;
        return new StartupReport(Entries, Unread);
    }
}

internal sealed class ManualTime : TimeProvider
{
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _now;

    public void Advance(double seconds) => _now += TimeSpan.FromSeconds(seconds).Ticks;
}

/// <summary>Открытый процесс, у которого можно только спрашивать: менять его должен контроллер.</summary>
internal sealed class FakeProcess(ProcessKey key) : IVerifiedProcess
{
    public bool WaitForExit(TimeSpan timeout) => true;

    public ProcessKey Key { get; } = key;

    public AffinityInfo? Affinity { get; init; }

    public ProcessPriority? Priority { get; init; }

    public ActionResult Terminate() => throw new NotSupportedException();

    public ActionResult Suspend() => throw new NotSupportedException();

    public ActionResult Resume() => throw new NotSupportedException();

    public ActionResult SetPriority(ProcessPriority priority) => throw new NotSupportedException();

    public ActionResult SetAffinity(ulong mask) => throw new NotSupportedException();

    public ActionResult SetSpeed(SpeedMode mode) => throw new NotSupportedException();

    public SpeedMode? GetSpeed() => null;

    public ProcessPriority? GetPriority() => Priority;

    public AffinityInfo? GetAffinity() => Affinity;

    public void Dispose()
    {
    }
}

/// <summary>Все интерфейсы Core сразу: ничего не делает, только запоминает вызовы.</summary>
internal sealed class FakePlatform
    : IProcessMonitor, IProcessController, IProcessDescriber, ISuspendedProcessStore, IProcessAccess
{
    public event Action<MonitorFrame>? FrameReady;

    public event Action<Exception>? CaptureFailed;

    public List<string> Calls { get; } = [];

    public int CallThread { get; private set; }

    public ActionResult Answer { get; set; } = ActionResult.Done;

    public ActionResult ConfirmedAnswer { get; set; } = ActionResult.Done;

    public TreePlan? Plan { get; set; }

    /// <summary>Чем кончилось закрытие корня дерева.</summary>
    public ActionResult RootAnswer { get; set; } = ActionResult.Done;

    /// <summary>Живые процессы. Кого здесь нет, тот завершился.</summary>
    public Dictionary<ProcessKey, FakeProcess> Alive { get; } = [];

    public List<SuspendedProcess> Frozen { get; } = [];

    /// <summary>Когда заморожены те, кого заморозит <see cref="Freeze"/>. Обычно позже любого кадра: кадр записи не противоречит.</summary>
    public DateTime FrozenAtUtc { get; set; } = DateTime.MaxValue;

    public Dictionary<ProcessKey, ActionResult> ResumeAnswers { get; } = [];

    public ProcessRights AskedRights { get; private set; }

    public int OpenThread { get; private set; }

    public Dictionary<ProcessKey, string> Paths { get; } = [];

    public MonitorFrame? LastFrame { get; private set; }

    public DemoService Service { get; } = new();

    public FakeTray Tray { get; } = new();

    public FakeAutostart Autostart { get; } = new();

    public FakeSettings Settings { get; } = new();

    public FakeRules Rules { get; } = new();

    public FakeStartup Startup { get; } = new();

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<IProcessMonitor>(this);
        services.AddSingleton<IProcessController>(this);
        services.AddSingleton<IProcessDescriber>(this);
        services.AddSingleton<ISuspendedProcessStore>(this);
        services.AddSingleton<IProcessAccess>(this);
        services.AddSingleton<IServiceClient>(Service);
        services.AddSingleton<ITrayIcon>(Tray);
        services.AddSingleton<IAutostart>(Autostart);
        services.AddSingleton<IAppSettings>(Settings);
        services.AddSingleton<IStartupSource>(Startup);
        services.AddSingleton<IRuleStore>(Rules);
        services.AddSingleton<IRuleLog>(Rules);
        services.AddSingleton<IFocusSource>(Rules);
        services.AddSingleton(CreateForecaster());
        services.AddSingleton(CreateSlowForecaster());
        services.AddSingleton(provider => CreateSlowKeeper(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(Eco);
        services.AddSingleton(provider => CreateGuard(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => CreateCloser(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<Func<RefusalReason, string>>(_ => reason => $"<{reason}>");
    }

    public CloseForecaster CreateForecaster() => new(Rules, Rules);

    public SlowForecaster CreateSlowForecaster() => new(Rules, _ => ProcessPriority.Normal, Rules, Rules);

    /// <summary>Приоритет меняет понарошку.</summary>
    public SlowKeeper CreateSlowKeeper(TimeProvider time) => new(this, _ => ProcessPriority.Normal, Rules, Rules, "фон", time);

    /// <summary>Закрывает понарошку: просьбы попадают в <see cref="Calls"/>.</summary>
    public RuleCloser CreateCloser(TimeProvider time) => new(this, CreateForecaster(), Rules, RuleTexts.NameOf, time);

    /// <summary>Тоже закрывает понарошку.</summary>
    public LaunchGuard CreateGuard(TimeProvider time) => new(this, this, Rules, Rules, this, Rules,
        new ProtectionContext(4000, 1, @"C:\Windows", @"C:\Program Files", @"C:\ProgramData"), RuleTexts.NameOf, time);

    public void Show(MonitorFrame frame)
    {
        LastFrame = frame;
        FrameReady?.Invoke(frame);
    }

    public void Fail() => CaptureFailed?.Invoke(new InvalidOperationException());

    public void Start(TimeSpan interval)
    {
    }

    public TimeSpan Interval { get; private set; }

    public void SetInterval(TimeSpan interval) => Interval = interval;

    public void RequestRefresh() => Calls.Add("refresh");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        CallThread = Environment.CurrentManagedThreadId;
        Calls.Add($"kill {key.Pid} {confirmed}");
        return confirmed ? ConfirmedAnswer : Answer;
    }

    public TreePlan PlanKillTree(ProcessKey root) => Plan!;

    public TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false)
    {
        Calls.Add($"killtree {root.Pid} {confirmed}");
        return new TreeResult(RootAnswer, [.. Plan!.Items.Select(item => new TreeResultItem(
            item.Key, item.ImageName, item.Verdict.Allowed ? ActionResult.Done : ActionResult.Refused(item.Verdict.Reason)))]);
    }

    public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        Calls.Add($"suspend {key.Pid} {confirmed}");
        return Answer;
    }

    public ActionResult Resume(ProcessKey key, ActionInitiator by)
    {
        CallThread = Environment.CurrentManagedThreadId;
        Calls.Add($"resume {key.Pid}");
        var result = ResumeAnswers.GetValueOrDefault(key, ActionResult.Done);
        if (result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited)
            Remove(key);
        return result;
    }

    public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false) => Answer;

    public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false)
    {
        CallThread = Environment.CurrentManagedThreadId;
        Calls.Add($"cores {key.Pid} {mask:X} {confirmed}");
        return confirmed ? ConfirmedAnswer : Answer;
    }

    public ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false)
    {
        CallThread = Environment.CurrentManagedThreadId;
        Calls.Add($"speed {key.Pid} {mode}");
        if (SpeedAnswers.TryGetValue(key, out var answer))
            return answer;

        Speeds[key] = mode;
        return ActionResult.Done;
    }

    /// <summary>Кому режим не поменять, хотя остальным можно.</summary>
    public Dictionary<ProcessKey, ActionResult> SpeedAnswers { get; } = [];

    public Dictionary<ProcessKey, SpeedMode> Speeds { get; } = [];

    /// <summary>Настоящий, но процессов под ним нет: просьбы попадают в <see cref="Calls"/>.</summary>
    public EcoKeeper Eco => field ??= new(this, this, Rules, this, key => Speeds.GetValueOrDefault(key), RuleTexts.NameOf);

    public IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights)
    {
        OpenThread = Environment.CurrentManagedThreadId;
        AskedRights |= rights;
        return Alive.GetValueOrDefault(key);
    }

    public ProcessDescription Describe(ProcessKey key) => new() { ImagePath = Paths.GetValueOrDefault(key) };

    public void Forget(IReadOnlyCollection<ProcessKey> exited)
    {
    }

    public IReadOnlyList<SuspendedProcess> GetAll()
    {
        lock (Frozen)
            return [.. Frozen];
    }

    /// <summary>Как будто Vahter заморозил эти процессы и они ещё живы.</summary>
    public void Freeze(params (int Pid, string Name)[] processes)
    {
        foreach (var (pid, name) in processes)
        {
            Frozen.Add(new SuspendedProcess(Tree.Key(pid), name, 1, FrozenAtUtc));
            Alive[Tree.Key(pid)] = new FakeProcess(Tree.Key(pid));
        }
    }

    public SuspendedProcess? Find(ProcessKey key) => null;

    public bool TrySet(SuspendedProcess process) => true;

    public void Remove(ProcessKey key)
    {
        lock (Frozen)
            Frozen.RemoveAll(process => process.Key == key);
    }

    /// <summary>Сколько раз просили убрать завершившихся.</summary>
    public int Pruned { get; private set; }

    public void Prune(ProcessSnapshot snapshot)
    {
        Pruned++;
        lock (Frozen)
            Frozen.RemoveAll(process => !snapshot.Processes.Any(sample => sample.Key == process.Key));
    }
}
