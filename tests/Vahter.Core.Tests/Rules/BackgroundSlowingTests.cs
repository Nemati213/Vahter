using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

/// <summary>Правило про фон с разрешением: приоритет понижается на самом деле и всегда возвращается.</summary>
public sealed class BackgroundSlowingTests : IDisposable
{
    private const string Chat = @"C:\Apps\Chat\chat.exe";
    private const string Node = @"C:\Program Files\nodejs\node.exe";
    private const string Compiler = @"C:\VS\cl.exe";
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);
    private static readonly TimeSpan JustNow = TimeSpan.Zero;

    private readonly Machine _machine = new() { Rules = RuleSet.Default with { IsSlowingOn = true } };
    private readonly ProcessKey _chat;
    private readonly ProcessKey _node;
    private BackgroundWatcher _watcher;

    public BackgroundSlowingTests()
    {
        _watcher = CreateWatcher();

        // Человек в чате, а чат запустил сборку
        _machine.Run(10, Machine.Editor, 1, Old);
        _chat = _machine.Run(1, Chat, 1, Old);
        _node = _machine.Run(2, Node, 2, TimeSpan.FromMinutes(1), parent: 1);
        _machine.Focus(FocusSample.Of(_chat));
        _machine.Show();
    }

    private IEnumerable<BackgroundNote> Notes => _machine.Log.Select(x => x.Background!);

    public void Dispose() => _watcher.Dispose();

    [Fact]
    public void Heavy_work_is_slowed_and_returned_when_the_processor_calms_down()
    {
        _machine.Load(_node, 95);
        Wait(5);
        Assert.Empty(_machine.PriorityCalls);
        Wait(60);

        Assert.Equal([(2, ProcessPriority.BelowNormal, ActionInitiator.Rule("фон"))], _machine.PriorityCalls);
        Assert.Equal((SlowForecast.WouldSlow, SlowResult.Slowed, null), (Notes.Single().Slow, Notes.Single().Result, Notes.Single().End));
        Assert.Equal(_node, Assert.Single(_machine.Slowed!).Key);

        _machine.Load(_node, 10);
        Wait(30);
        Assert.Equal((2, ProcessPriority.Normal, ActionInitiator.Rule("фон")), _machine.PriorityCalls[1]);
        Assert.Equal((SlowResult.Slowed, SlowEnd.CalmedDown, TimeSpan.FromSeconds(85)), (Notes.Last().Result, Notes.Last().End, Notes.Last().Lasted));

        // Больше никого не трогали, и на диске пусто
        Wait(600);
        Assert.Equal((2, 2), (_machine.PriorityCalls.Count, _machine.Log.Count));
        Assert.Empty(_machine.Slowed!);
    }

    [Fact]
    public void Light_neighbour_of_the_same_file_is_left_alone()
    {
        // У чата бывает десяток node: один собирает, остальные ждут просьб, и тормозить их вредно
        for (var pid = 20; pid < 30; pid++)
            _machine.Load(_machine.Run(pid, Node, 0.1, Old, parent: 1), 0.05);
        _machine.Load(_node, 95);
        Wait(60);

        Assert.Equal([2], _machine.PriorityCalls.Select(x => x.Pid));
    }

    [Fact]
    public void Many_small_processes_that_are_heavy_together_are_all_slowed()
    {
        for (var pid = 100; pid < 130; pid++)
            _machine.Load(_machine.Run(pid, Compiler, 0.1, TimeSpan.FromMinutes(1), parent: 2), 3);
        Wait(60);

        Assert.Equal(Enumerable.Range(100, 30), _machine.PriorityCalls.Select(x => x.Pid).Order());
        Assert.Single(_machine.Log);
    }

    [Fact]
    public void Helper_that_got_the_priority_from_its_parent_gets_the_usual_one_back()
    {
        Slow();
        var same = _machine.Run(3, Node, 0.1, JustNow, parent: 2);
        var other = _machine.Run(4, @"C:\Apps\browser.exe", 0.1, JustNow, parent: 2);
        var grandchild = _machine.Run(5, @"C:\Apps\helper.exe", 0.1, JustNow, parent: 4);
        Assert.All([same, other, grandchild], key => Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(key)));

        // Сразу, не дожидаясь пяти секунд
        Tick();
        Assert.Equal([ProcessPriority.BelowNormal, ProcessPriority.Normal, ProcessPriority.Normal], PrioritiesOf(same, other, grandchild));

        _machine.Load(_node, 10);
        Wait(40);
        Assert.All([_node, same, other, grandchild], key => Assert.Equal(ProcessPriority.Normal, _machine.PriorityOf(key)));
    }

    [Fact]
    public void Child_born_between_the_last_frame_and_the_return_is_found()
    {
        Slow();
        _machine.Load(_node, 10);
        Wait(25);
        _machine.Time.Advance(TimeSpan.FromSeconds(4));
        var late = _machine.Run(3, Compiler, 0.1, JustNow, parent: 2);
        _machine.Close(_node);
        _machine.Time.Advance(TimeSpan.FromSeconds(1));
        _machine.Show();
        Tick();

        Assert.Equal(ProcessPriority.Normal, _machine.PriorityOf(late));
        Tick();
        Assert.Empty(_machine.Slowed!);
    }

    [Fact]
    public void Priority_changed_by_somebody_else_is_not_ours_to_return()
    {
        Slow();
        _machine.Priorities[_node] = ProcessPriority.Idle;

        // И ребёнок, который снизил себе приоритет сам, уже после того как мы о нём спросили
        var child = _machine.Run(3, Compiler, 0.1, JustNow, parent: 2);
        _machine.Priorities[child] = ProcessPriority.Normal;
        Tick();
        _machine.Priorities[child] = ProcessPriority.BelowNormal;
        _machine.Load(_node, 10);
        Wait(60);

        Assert.Equal([ProcessPriority.Idle, ProcessPriority.BelowNormal], PrioritiesOf(_node, child));
        Assert.Single(_machine.PriorityCalls);
    }

    [Fact]
    public void Opened_program_is_fast_again_at_once()
    {
        _machine.Focus(FocusSample.Nobody);
        _machine.Load(_chat, 95);
        Wait(20);
        Assert.Equal([ProcessPriority.BelowNormal], PrioritiesOf(_chat));
        Assert.Equal(0, _machine.Refreshes);

        // Кадр просят раньше срока, но только когда окно и правда сменилось
        _machine.Focus(FocusSample.Of(_chat));
        _machine.Focus(FocusSample.Of(_chat));
        Assert.Equal(1, _machine.Refreshes);
        Tick();

        Assert.Equal([ProcessPriority.Normal], PrioritiesOf(_chat));
        Assert.Equal(SlowEnd.Opened, Notes.Last().End);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Switched_off_means_returned_at_once(bool isRuleOn, bool isSlowingOn)
    {
        Slow();
        _machine.Rules = _machine.Rules with { IsBackgroundOn = isRuleOn, IsSlowingOn = isSlowingOn };
        Tick();

        Assert.Equal(ProcessPriority.Normal, _machine.PriorityOf(_node));
        Assert.Equal((SlowResult.Slowed, SlowEnd.SwitchedOff), (Notes.Last().Result, Notes.Last().End));
        Wait(120);
        Assert.Equal(2, _machine.PriorityCalls.Count);
    }

    [Fact]
    public void Permission_given_on_the_way_starts_the_count_again()
    {
        _machine.Rules = RuleSet.Default;
        _machine.Load(_node, 95);
        Wait(60);
        Assert.Equal(SlowResult.Recorded, Assert.Single(Notes).Result);

        _machine.Rules = RuleSet.Default with { IsSlowingOn = true };
        Wait(5);
        Assert.Empty(_machine.PriorityCalls);
        Wait(10);
        Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(_node));
        Assert.Equal([SlowResult.Recorded, SlowResult.Slowed], Notes.Select(x => x.Result));
    }

    [Fact]
    public void Sleep_screen_and_sound_return_it_too()
    {
        Slow();
        _machine.Time.Advance(TimeSpan.FromHours(3));
        _machine.Show();
        Assert.Equal((SlowEnd.Slept, ProcessPriority.Normal), (Notes.Last().End, _machine.PriorityOf(_node)));

        Wait(20);
        Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(_node));
        _machine.IsScreenOn = false;
        Wait(5);
        Assert.Equal((SlowEnd.NobodyAtScreen, ProcessPriority.Normal), (Notes.Last().End, _machine.PriorityOf(_node)));

        _machine.IsScreenOn = true;
        Wait(20);
        Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(_node));
        _machine.Sounding = [2];
        Wait(5);
        Assert.Equal((SlowEnd.Sound, ProcessPriority.Normal), (Notes.Last().End, _machine.PriorityOf(_node)));
    }

    [Fact]
    public void Closing_vahter_returns_everybody_even_those_it_has_not_seen_yet()
    {
        Slow();
        var child = _machine.Run(3, Compiler, 0.1, JustNow, parent: 2);
        ProcessKey? last = null;
        _machine.OnCapture = () => last ??= _machine.Run(4, Compiler, 0.1, JustNow, parent: 3);
        _watcher.Dispose();

        Assert.All([_node, child, last!.Value], key => Assert.Equal(ProcessPriority.Normal, _machine.PriorityOf(key)));
        Assert.Equal(SlowEnd.VahterClosed, Notes.Last().End);
        Assert.Empty(_machine.Slowed!);

        // Второй раз и кадр вдогонку уже ничего не делают
        var calls = _machine.PriorityCalls.Count;
        _watcher.Dispose();
        Wait(60);
        Assert.Equal((calls, 2), (_machine.PriorityCalls.Count, _machine.Log.Count));
    }

    [Fact]
    public void Failed_snapshot_does_not_stop_the_return()
    {
        Slow();
        _machine.OnCapture = () => throw new InvalidOperationException();
        _watcher.Dispose();

        Assert.Equal(ProcessPriority.Normal, _machine.PriorityOf(_node));
    }

    [Fact]
    public void After_a_crash_the_next_run_returns_everything_even_with_the_rule_off()
    {
        Slow();

        // Прежний Vahter упал: список остался на диске, а подопытный запустил ещё одного
        var saved = _machine.Slowed;
        _machine.Time.Advance(TimeSpan.FromSeconds(3));
        var child = _machine.Run(3, Compiler, 0.1, JustNow, parent: 2);
        _watcher.Dispose();
        (_machine.Slowed, _machine.Priorities[_node], _machine.Priorities[child]) = (saved, ProcessPriority.BelowNormal, ProcessPriority.BelowNormal);

        _machine.Rules = RuleSet.Default with { IsBackgroundOn = false };
        _watcher = CreateWatcher();
        _machine.Show();
        Assert.Equal([ProcessPriority.Normal, ProcessPriority.Normal], PrioritiesOf(_node, child));
        Tick();
        Assert.Empty(_machine.Slowed!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void List_that_cannot_be_kept_forbids_slowing(bool isReadable)
    {
        _machine.IsDiskFull = true;
        if (!isReadable)
            _machine.Slowed = null;
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Empty(_machine.PriorityCalls);
        Assert.Equal(SlowResult.Failed, Assert.Single(Notes).Result);
    }

    [Fact]
    public void Refusal_is_told_once_and_not_asked_again()
    {
        _machine.PriorityAnswers[_node] = ActionResult.AccessDenied;
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Single(_machine.PriorityCalls);
        Assert.Equal((SlowForecast.WouldSlow, SlowResult.Failed, null), (Notes.Single().Slow, Notes.Single().Result, Notes.Single().End));
        Assert.Empty(_machine.Slowed!);
    }

    [Fact]
    public void Return_that_fails_is_tried_again_but_not_forever()
    {
        Slow();
        _machine.PriorityAnswers[_node] = ActionResult.AccessDenied;
        _machine.Load(_node, 10);
        Wait(30);
        Assert.Equal(2, _machine.PriorityCalls.Count);
        Assert.Single(_machine.Slowed!);

        Wait(600);
        Assert.Equal(4, _machine.PriorityCalls.Count);
        Assert.Empty(_machine.Slowed!);
    }

    [Fact]
    public void New_processes_of_the_slowed_work_are_slowed_as_they_come()
    {
        Slow();

        // Запустил его не приторможенный, поэтому приоритет у него обычный
        var second = _machine.Run(3, Node, 0.1, JustNow, parent: 1);
        _machine.Load(_node, 50);
        _machine.Load(second, 45);
        Wait(10);

        Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(second));
        Assert.Single(_machine.Log);
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void What_policy_protects_is_never_slowed(VerdictKind kind)
    {
        _machine.Verdicts[_node] = new ProtectionVerdict(kind, RefusalReason.Explorer);
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Empty(_machine.PriorityCalls);
        Assert.Equal((SlowForecast.Protected, SlowResult.Recorded), (Notes.Single().Slow, Notes.Single().Result));
    }

    private BackgroundWatcher CreateWatcher() => new(
        _machine, _machine, _machine, _machine, _machine, new SlowForecaster(_machine, _machine.PriorityOf, _machine, _machine),
        _machine.CreateKeeper(), _machine.Time);

    private ProcessPriority?[] PrioritiesOf(params ProcessKey[] keys) => [.. keys.Select(_machine.PriorityOf)];

    /// <summary>Сборка занимает процессор, и правило её притормозило.</summary>
    private void Slow()
    {
        _machine.Load(_node, 95);
        Wait(20);
        Assert.Equal(ProcessPriority.BelowNormal, _machine.PriorityOf(_node));
        Assert.Single(_machine.PriorityCalls);
    }

    private void Wait(int seconds) => _machine.Wait(TimeSpan.FromSeconds(seconds));

    private void Tick() => _machine.Wait(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
}
