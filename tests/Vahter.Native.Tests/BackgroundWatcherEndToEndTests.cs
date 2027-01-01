using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Native.Tests;

/// <summary>
/// Правило про фон на настоящем процессе: снимки, политика, приоритет и журнал тоже настоящие. Подставлено одно: компьютер
/// будто бы забит. Грузить его целиком ради теста нельзя, поэтому подопытный занимает одно ядро.
/// </summary>
public sealed class BackgroundWatcherEndToEndTests : IDisposable, IProcessMonitor, IFocusSource, IRuleStore, IRuleLog, IScreenAttention, ISoundActivity
{
    // Будто бы ядро одно: тогда подопытный тяжёлый, даже если на занятом компьютере ему достанется двадцатая часть ядра
    private const int Cores = 1;

    private readonly TargetFolder _folder = new();
    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);
    private readonly ProcessInspector _inspector = new();
    private readonly ProcessTreeBuilder _trees = new(TimeProvider.System, Cores);
    private readonly HandTime _time = new();
    private readonly List<RuleTrigger> _log = [];
    private readonly JsonLinesActionJournal _journal;
    private readonly JsonSlowedStore _slowed;
    private readonly BackgroundWatcher _watcher;
    private ProcessSnapshot? _previous;
    private RuleSet _rules = RuleSet.Default;

    public BackgroundWatcherEndToEndTests()
    {
        var policy = new ProtectionPolicy(
            _inspector, ProtectionContexts.Create() with { WindowsDirectory = _folder.WindowsDirectory, MustKnowOwner = true });
        _journal = new JsonLinesActionJournal(Path.Combine(_folder.Root, "journal.jsonl"), TimeProvider.System);
        _slowed = new JsonSlowedStore(Path.Combine(_folder.Root, "slowed.json"));
        var controller = new ProcessController(
            policy,
            new ProcessAccess(),
            _source,
            _inspector,
            _journal,
            new JsonSuspendedProcessStore(Path.Combine(_folder.Root, "suspended.json")),
            TimeProvider.System);

        // Часы у правила ручные, а у того, кто ищет детей, настоящие: он сверяет их со временем запуска процессов
        var keeper = new SlowKeeper(controller, PriorityOf, _source, _slowed, "проверка", TimeProvider.System);
        _watcher = new BackgroundWatcher(
            this, this, new ProcessDescriber(), this, this, new SlowForecaster(policy, PriorityOf, this, this), keeper, _time);
        Observed?.Invoke(FocusSample.Nobody);
    }

    public event Action<MonitorFrame>? FrameReady;

    public event Action<FocusSample>? Observed;

    event Action<Exception>? IProcessMonitor.CaptureFailed
    {
        add { }
        remove { }
    }

    public MonitorFrame? LastFrame => null;

    public void Dispose()
    {
        _watcher.Dispose();
        _source.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void Heavy_process_is_written_down_and_keeps_its_priority()
    {
        using var target = TestTargetProcess.Start("--cpu");
        Show(target, times: 5);

        var record = Assert.Single(_log);
        Assert.Equal(("Vahter.TestTarget.exe", SlowForecast.WouldSlow), (record.ProgramName, record.Background!.Slow));
        Assert.InRange(record.Background.CpuPercent, BackgroundRule.HeavyPercent, 100);
        Assert.Equal(ProcessPriority.Normal, PriorityOf(target.Key));
        Assert.Empty(_journal.ReadRecent(10));
    }

    [Fact]
    public void With_permission_it_is_slowed_and_returned_together_with_a_child_born_slow()
    {
        _rules = RuleSet.Default with { IsSlowingOn = true };
        var name = $"Vahter.Tests.{Guid.NewGuid():N}";
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        using var target = TestTargetProcess.Start("--cpu", "--children", "1", "--after", name);
        Show(target, times: 5);
        Assert.Equal(SlowResult.Slowed, Assert.Single(_log).Background!.Result);
        Assert.Equal(ProcessPriority.BelowNormal, PriorityOf(target.Key));
        Assert.Equal(target.Key, Assert.Single(_slowed.Get()!).Key);

        // Windows отдаёт ребёнку пониженный приоритет, и возврат родителя его не поднял бы
        signal.Set();
        Assert.True(SpinWait.SpinUntil(() => target.Descendants.Count == 1, TimeSpan.FromSeconds(60)));
        var child = target.Descendants[0];
        Assert.Equal(ProcessPriority.BelowNormal, PriorityOf(child));

        _watcher.Dispose();
        Assert.Equal((ProcessPriority.Normal, ProcessPriority.Normal), (PriorityOf(target.Key), PriorityOf(child)));
        Assert.Empty(_slowed.Get()!);
        Assert.Equal(SlowEnd.VahterClosed, _log[^1].Background!.End);
        var entries = _journal.ReadRecent(10);
        Assert.True(entries.Count >= 3, $"В журнале {entries.Count}");
        Assert.All(entries, entry => Assert.Equal(
            (ProcessAction.SetPriority, ActionInitiator.Rule("проверка"), true), (entry.Action, entry.Initiator, entry.Result.Succeeded)));
    }

    [Fact]
    public void Priority_the_program_chose_itself_is_seen()
    {
        // Не пониженный: ему на занятом компьютере процессора не достаётся совсем
        using var target = TestTargetProcess.Start("--cpu");
        using (var opened = new ProcessAccess().OpenVerified(target.Key, ProcessRights.SetInformation))
            Assert.True(opened!.SetPriority(ProcessPriority.AboveNormal).Succeeded);
        Show(target, times: 5);

        Assert.Equal(SlowForecast.OwnPriority, Assert.Single(_log).Background!.Slow);
    }

    [Fact]
    public void System_name_is_refused()
    {
        using var target = TestTargetProcess.StartFile(_folder.AddTarget(@"Windows\System32", "svchost.exe"), "--cpu");
        Show(target, times: 5);

        Assert.Equal(SlowForecast.Protected, Assert.Single(_log).Background!.Slow);
    }

    private static ProcessPriority? PriorityOf(ProcessKey key)
    {
        using var process = new ProcessAccess().OpenVerified(key, ProcessRights.None);
        return process?.GetPriority();
    }

    /// <summary>Кадры из одного подопытного: чужие тяжёлые программы на этом компьютере тесту не нужны.</summary>
    private void Show(TestTargetProcess target, int times)
    {
        for (var i = 0; i < times; i++)
        {
            var all = _source.Capture();
            var own = all with { Processes = [.. all.Processes.Where(x => x.Key == target.Key)], IdleTime = 0 };
            var tree = _trees.Build(_previous, own);
            var programs = new ProgramAggregator(_ => null).Aggregate(tree);
            _previous = own;
            _time.Advance(TimeSpan.FromSeconds(5));
            FrameReady?.Invoke(new MonitorFrame(DateTime.UtcNow, tree, programs, default, MemoryPressure.None));
            Thread.Sleep(300);
        }
    }

    RuleSet IRuleStore.Get() => _rules;

    bool IRuleStore.TrySet(RuleSet rules) => false;

    bool IRuleStore.TryUpdate(Func<RuleSet, RuleSet> change) => false;

    void IRuleLog.Write(RuleTrigger trigger) => _log.Add(trigger);

    IReadOnlyList<RuleTrigger> IRuleLog.ReadRecent(int count) => _log;

    bool IScreenAttention.CanSeeWarning() => true;

    bool IScreenAttention.IsScreenVisible() => true;

    IReadOnlySet<int>? ISoundActivity.GetProcessIds() => new HashSet<int>();

    void IFocusSource.Start()
    {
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

    private sealed class HandTime : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan time) => _now += time.Ticks;
    }
}
