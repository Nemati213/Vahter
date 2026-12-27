using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.Journal;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Native.Tests;

/// <summary>Правило закрывает настоящий процесс: политика, снимки и журнал тоже настоящие. Подопытного запускает сам тест.</summary>
public sealed class RuleCloserEndToEndTests : IAsyncDisposable
{
    private static readonly ActionInitiator Rule = ActionInitiator.Rule("проверка");

    private readonly TargetFolder _folder = new();
    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);
    private readonly ProcessInspector _inspector = new();
    private readonly JsonLinesActionJournal _journal;
    private readonly RuleCloser _closer;
    private readonly HandTime _time = new();
    private readonly List<RuleTrigger> _finished = [];

    public RuleCloserEndToEndTests()
    {
        // Так же, как в приложении: не узнали хозяина процесса, значит не трогаем
        var policy = new ProtectionPolicy(
            _inspector, ProtectionContexts.Create() with { WindowsDirectory = _folder.WindowsDirectory, MustKnowOwner = true });
        _journal = new JsonLinesActionJournal(Path.Combine(_folder.Root, "journal.jsonl"), TimeProvider.System);
        var controller = new ProcessController(
            policy,
            new ProcessAccess(),
            _source,
            _inspector,
            _journal,
            new JsonSuspendedProcessStore(Path.Combine(_folder.Root, "suspended.json")),
            TimeProvider.System);
        var log = new JsonLinesRuleLog(Path.Combine(_folder.Root, "rules-log.jsonl"));
        _closer = new RuleCloser(controller, new CloseForecaster(policy, new Watched()), log, _ => Rule.RuleName!, _time);
        _closer.Finished += x =>
        {
            lock (_finished)
                _finished.Add(x);
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _closer.DisposeAsync();
        _source.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void Whole_tree_is_closed_in_the_name_of_the_rule()
    {
        using var target = TestTargetProcess.Start("--children", "2");
        using var neighbour = TestTargetProcess.Start();
        Run(target, warn: 55);
        Assert.False(target.HasExited);

        Run(target, warn: 10);
        Assert.True(SpinWait.SpinUntil(() => { lock (_finished) return _finished.Count == 1; }, TimeSpan.FromSeconds(30)));

        Assert.Equal(RuleStep.Closed, _finished[0].Step);
        Assert.All([target.Key, .. target.Descendants], key => Assert.False(TestTargetProcess.IsAlive(key)));
        Assert.True(TestTargetProcess.IsAlive(neighbour.Key));
        var entries = _journal.ReadRecent(100);
        Assert.Contains(entries, x => x.Target == target.Key && x.Result.Succeeded);
        Assert.All(entries, x => Assert.Equal(Rule, x.Initiator));
    }

    [Theory]
    [InlineData(@"Windows\System32", "svchost.exe")]
    [InlineData("Windows", "explorer.exe")]
    [InlineData("Fake", "sihost.exe")]
    public void System_names_are_not_even_warned_about(string directory, string name)
    {
        using var target = TestTargetProcess.StartFile(_folder.AddTarget(directory, name));
        Run(target, warn: 600);

        Assert.True(TestTargetProcess.IsAlive(target.Key));
        Assert.Empty(_finished);
        Assert.Empty(_journal.ReadRecent(10));
    }

    /// <summary>Правило сработало, памяти нет, и так проходит столько секунд.</summary>
    private void Run(TestTargetProcess target, int warn)
    {
        var tree = new ProcessTreeBuilder(TimeProvider.System, 1).Build(null, _source.Capture());
        Assert.True(tree.TryGet(target.Key, out var root));
        var path = _inspector.Inspect(target.Key)!.ImagePath!;
        var program = new WatchedProgram
        {
            Key = target.Key.ToString(),
            Name = root.Sample.ImageName,
            Path = path,
            Roots = [target.Key],
            PrivateBytes = 10,
            WorkingSetBytes = 5,
            IsManyInside = false,
        };
        var rule = new LimitRule(ProgramIdentity.FromPath(path)!, 1, TimeSpan.FromMinutes(1), IsOn: true, RuleReaction.Close);
        var frame = new MonitorFrame(
            DateTime.UtcNow,
            tree,
            [new ProgramSummary { Id = "target", ImageName = program.Name, Roots = [target.Key], ProcessCount = root.SubtreeCount, Total = root.Subtree }],
            default,
            new MemoryPressure(PressureLevel.Critical, PressureLevel.Normal, []));
        _closer.Ask(new RuleMatch(program, rule, 0));
        for (var second = 0; second < warn; second += 5)
        {
            _closer.Check([program], new RuleSet(false, [rule]), frame, FocusSample.Nobody);
            _time.Advance(TimeSpan.FromSeconds(5));
        }

        _closer.Check([program], new RuleSet(false, [rule]), frame, FocusSample.Nobody);
    }

    private sealed class Watched : IScreenAttention
    {
        public bool CanSeeWarning() => true;

        public bool IsScreenVisible() => true;
    }

    private sealed class HandTime : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public void Advance(TimeSpan time) => _now += time.Ticks;
    }
}
