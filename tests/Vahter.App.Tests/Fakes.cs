using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Lists;
using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;

namespace Vahter.App.Tests;

/// <summary>Дерево для тестов. Настоящий сборщик живёт в Core и проверяется там.</summary>
internal static class Tree
{
    public static ProcessKey Key(int pid) => new(pid, 1000 + pid);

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

    public Task<bool> ConfirmAsync(Question question)
    {
        Asked.Add(question);
        return Task.FromResult(answer);
    }
}

/// <summary>Все интерфейсы Core сразу: ничего не делает, только запоминает вызовы.</summary>
internal sealed class FakePlatform : IProcessMonitor, IProcessController, IProcessDescriber, ISuspendedProcessStore
{
    public event Action<MonitorFrame>? FrameReady;

    public event Action<Exception>? CaptureFailed
    {
        add { }
        remove { }
    }

    public List<string> Calls { get; } = [];

    public int CallThread { get; private set; }

    public ActionResult Answer { get; set; } = ActionResult.Done;

    public ActionResult ConfirmedAnswer { get; set; } = ActionResult.Done;

    public TreePlan? Plan { get; set; }

    public MonitorFrame? LastFrame { get; private set; }

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<IProcessMonitor>(this);
        services.AddSingleton<IProcessController>(this);
        services.AddSingleton<IProcessDescriber>(this);
        services.AddSingleton<ISuspendedProcessStore>(this);
        services.AddSingleton<Func<RefusalReason, string>>(_ => reason => $"<{reason}>");
    }

    public void Show(MonitorFrame frame)
    {
        LastFrame = frame;
        FrameReady?.Invoke(frame);
    }

    public void Start(TimeSpan interval)
    {
    }

    public void SetInterval(TimeSpan interval)
    {
    }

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
        Calls.Add($"killtree {root.Pid}");
        return new TreeResult(Answer, [.. Plan!.Items.Select(item => new TreeResultItem(
            item.Key, item.ImageName, item.Verdict.Allowed ? ActionResult.Done : ActionResult.Refused(item.Verdict.Reason)))]);
    }

    public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false) => Answer;

    public ActionResult Resume(ProcessKey key, ActionInitiator by) => Answer;

    public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false) => Answer;

    public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false) => Answer;

    public ProcessDescription Describe(ProcessKey key) => ProcessDescription.Unknown;

    public void Forget(IReadOnlyCollection<ProcessKey> exited)
    {
    }

    public IReadOnlyList<SuspendedProcess> GetAll() => [];

    public SuspendedProcess? Find(ProcessKey key) => null;

    public bool TrySet(SuspendedProcess process) => true;

    public void Remove(ProcessKey key)
    {
    }

    public void Prune(ProcessSnapshot snapshot)
    {
    }
}
