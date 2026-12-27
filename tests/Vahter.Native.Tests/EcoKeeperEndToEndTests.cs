using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;

namespace Vahter.Native.Tests;

/// <summary>Экономичный режим на настоящих процессах: снимки, политика, Windows и журнал тоже настоящие.</summary>
public sealed class EcoKeeperEndToEndTests : IDisposable, IProcessMonitor
{
    private readonly TargetFolder _folder = new();
    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);
    private readonly ProcessTreeBuilder _trees = new(TimeProvider.System, 1);
    private readonly ProcessDescriber _describer = new();
    private readonly JsonLinesActionJournal _journal;
    private readonly JsonRuleStore _rules;
    private readonly EcoKeeper _keeper;

    public EcoKeeperEndToEndTests()
    {
        var inspector = new ProcessInspector();
        var policy = new ProtectionPolicy(
            inspector, ProtectionContexts.Create() with { WindowsDirectory = _folder.WindowsDirectory, MustKnowOwner = true });
        _journal = new JsonLinesActionJournal(Path.Combine(_folder.Root, "journal.jsonl"), TimeProvider.System);
        _rules = new JsonRuleStore(Path.Combine(_folder.Root, "rules.json"));
        var controller = new ProcessController(
            policy,
            new ProcessAccess(),
            _source,
            inspector,
            _journal,
            new JsonSuspendedProcessStore(Path.Combine(_folder.Root, "suspended.json")),
            TimeProvider.System);
        _keeper = new EcoKeeper(this, _describer, _rules, controller, SpeedOf, _ => "проверка");
    }

    public event Action<MonitorFrame>? FrameReady;

    event Action<Exception>? IProcessMonitor.CaptureFailed
    {
        add { }
        remove { }
    }

    public MonitorFrame? LastFrame { get; private set; }

    public void Dispose()
    {
        _keeper.Dispose();
        _source.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void Whole_tree_is_slowed_and_returned_and_a_neighbour_is_not_touched()
    {
        using var target = TestTargetProcess.Start("--children", "2");
        using var neighbour = TestTargetProcess.StartFile(_folder.AddTarget("Other", "Vahter.TestTarget.exe"));
        ProcessKey[] tree = [target.Key, .. target.Descendants];
        Show([.. tree, neighbour.Key]);

        var change = Turn(target.Key, isOn: true)!;
        Assert.Equal((ActionResult.Done, 0), (change.Root, change.Left));
        Assert.All(tree, key => Assert.Equal(SpeedMode.Eco, SpeedOf(key)));
        Assert.Equal(SpeedMode.Auto, SpeedOf(neighbour.Key));

        Assert.Equal(ActionResult.Done, Turn(target.Key, isOn: false)!.Root);
        Assert.All(tree, key => Assert.Equal(SpeedMode.Auto, SpeedOf(key)));
        var entries = _journal.ReadRecent(100);
        Assert.Equal(tree.Length * 2, entries.Count);
        Assert.All(entries, entry => Assert.Equal((ProcessAction.SetSpeed, ActionInitiator.User, true), (entry.Action, entry.Initiator, entry.Result.Succeeded)));
    }

    [Fact]
    public void New_run_of_the_chosen_program_is_slowed_by_itself()
    {
        using (var first = TestTargetProcess.Start())
        {
            Show([first.Key]);
            Turn(first.Key, isOn: true);
        }

        using var second = TestTargetProcess.Start();
        Show([second.Key]);

        Assert.Equal(SpeedMode.Eco, SpeedOf(second.Key));
        Assert.Equal(ActionInitiator.Rule("проверка"), _journal.ReadRecent(1)[0].Initiator);
    }

    [Fact]
    public void System_name_is_refused_and_not_remembered()
    {
        using var target = TestTargetProcess.StartFile(_folder.AddTarget(@"Windows\System32", "svchost.exe"));
        Show([target.Key]);

        Assert.Equal(RefusalReason.ServiceHost, Turn(target.Key, isOn: true)!.Root.Reason);
        Assert.Equal(SpeedMode.Auto, SpeedOf(target.Key));
        Assert.Empty(_rules.Get().EcoPrograms);
    }

    private static SpeedMode? SpeedOf(ProcessKey key)
    {
        using var process = new ProcessAccess().OpenVerified(key, ProcessRights.None);
        return process?.GetSpeed();
    }

    private EcoChange? Turn(ProcessKey root, bool isOn) =>
        _keeper.Turn(LastFrame!.Programs.Single(program => program.Roots.Contains(root)).Id, isOn);

    /// <summary>Кадр только из подопытных: остальные программы этого компьютера тесту не нужны.</summary>
    private void Show(ProcessKey[] keys)
    {
        var all = _source.Capture();
        var tree = _trees.Build(null, all with { Processes = [.. all.Processes.Where(x => keys.Contains(x.Key))] });
        var programs = new ProgramAggregator(key => _describer.Describe(key).ImagePath).Aggregate(tree);
        LastFrame = new MonitorFrame(DateTime.UtcNow, tree, programs, default, MemoryPressure.None);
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

    ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;
}
