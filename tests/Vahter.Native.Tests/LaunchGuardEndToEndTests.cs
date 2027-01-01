using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Native.Tests;

/// <summary>Запрет запуска на настоящих процессах. Запрещена копия подопытного в своей папке, остальные её не касаются.</summary>
public sealed class LaunchGuardEndToEndTests : IAsyncDisposable, IProcessMonitor
{
    private readonly TargetFolder _folder = new();
    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);
    private readonly ProcessTreeBuilder _trees = new(TimeProvider.System, 1);
    private readonly JsonLinesActionJournal _journal;
    private readonly JsonRuleStore _rules;
    private readonly LaunchGuard _guard;
    private readonly List<RuleTrigger> _finished = [];

    public LaunchGuardEndToEndTests()
    {
        var inspector = new ProcessInspector();
        var context = ProtectionContexts.Create() with { WindowsDirectory = _folder.WindowsDirectory, MustKnowOwner = true };
        var policy = new ProtectionPolicy(inspector, context);
        _journal = new JsonLinesActionJournal(Path.Combine(_folder.Root, "journal.jsonl"), TimeProvider.System);
        _rules = new JsonRuleStore(Path.Combine(_folder.Root, "rules.json"));
        var controller = new ProcessController(
            policy,
            new ProcessAccess(),
            new NtProcessSnapshotSource(TimeProvider.System),
            inspector,
            _journal,
            new JsonSuspendedProcessStore(Path.Combine(_folder.Root, "suspended.json")),
            TimeProvider.System);
        _guard = new LaunchGuard(
            this, new ProcessDescriber(), _rules, new JsonLinesRuleLog(Path.Combine(_folder.Root, "rules-log.jsonl")),
            controller, policy, context, _ => "проверка", TimeProvider.System);
        _guard.Finished += record =>
        {
            lock (_finished)
                _finished.Add(record);
        };
    }

    public event Action<MonitorFrame>? FrameReady;

    event Action<Exception>? IProcessMonitor.CaptureFailed
    {
        add { }
        remove { }
    }

    public MonitorFrame? LastFrame { get; private set; }

    public async ValueTask DisposeAsync()
    {
        await _guard.DisposeAsync();
        _source.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void New_launch_is_closed_with_its_children_and_the_open_one_works_on()
    {
        var path = _folder.AddTarget("Banned", "Vahter.TestTarget.exe");
        using var open = TestTargetProcess.StartFile(path);
        using var namesake = TestTargetProcess.Start();
        Assert.Null(_guard.FindObstacle(ProgramIdentity.FromPath(path)!));
        _rules.TrySet(RuleSet.Default.With(new BanRule(ProgramIdentity.FromPath(path)!, IsOn: true)));
        Show();

        using var launch = TestTargetProcess.StartFile(path, "--children", "2");
        Show();
        Assert.True(SpinWait.SpinUntil(() => { lock (_finished) return _finished.Count == 1; }, TimeSpan.FromSeconds(30)));

        Assert.All([launch.Key, .. launch.Descendants], key => Assert.False(TestTargetProcess.IsAlive(key)));
        Assert.True(TestTargetProcess.IsAlive(open.Key));
        Assert.True(TestTargetProcess.IsAlive(namesake.Key));
        Assert.Equal((RuleStep.Closed, path), (Assert.Single(_finished).Step, _finished[0].ProgramPath));
        Assert.All(_journal.ReadRecent(100), entry => Assert.Equal(ActionInitiator.Rule("проверка"), entry.Initiator));
    }

    [Fact]
    public void Program_from_the_windows_folder_cannot_be_banned()
    {
        var path = _folder.AddTarget(@"Windows\System32", "Taskmgr.exe");

        Assert.Equal(RefusalReason.PartOfWindows, _guard.FindObstacle(ProgramIdentity.FromPath(path)!));
    }

    /// <summary>Кадр только из подопытных: остальные программы этого компьютера тесту не нужны.</summary>
    private void Show()
    {
        var all = _source.Capture();
        var tree = _trees.Build(null, all with { Processes = [.. all.Processes.Where(x => x.ImageName == "Vahter.TestTarget.exe")] });
        LastFrame = new MonitorFrame(DateTime.UtcNow, tree, [], default, MemoryPressure.None);
        FrameReady?.Invoke(LastFrame);
    }

    void IProcessMonitor.Start(TimeSpan interval)
    {
    }

    void IProcessMonitor.SetInterval(TimeSpan interval)
    {
    }

    void IProcessMonitor.RequestRefresh()
    {
    }
}
