using System.Diagnostics;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Core.Tests.Actions;

public sealed class ProcessControllerTests
{
    private static readonly ActionInitiator User = ActionInitiator.User;

    private readonly FakeMachine _machine = new();

    [Fact]
    public void Kill_goes_through_policy_then_open_then_journal()
    {
        var app = _machine.Add(10, 100);

        Assert.Equal(ActionResult.Done, _machine.Controller().Kill(app.Key, User));

        Assert.Equal("policy open kill wait journal", string.Join(' ', _machine.Log));
        Assert.Equal(1, app.Disposed);
        Assert.Equal(@"C:\Apps\app.exe", Assert.Single(_machine.Entries).TargetPath);
    }

    [Fact]
    public void Refusal_never_reaches_the_process_even_when_confirmed()
    {
        var app = _machine.Add(10, 100);
        _machine.Verdicts[app.Key] = ProtectionVerdict.Refuse(RefusalReason.Defender);
        var controller = _machine.Controller();
        var refused = ActionResult.Refused(RefusalReason.Defender);

        Assert.Equal(refused, controller.Kill(app.Key, User, confirmed: true));
        Assert.Equal(refused, controller.Suspend(app.Key, User, confirmed: true));
        Assert.Equal(refused, controller.Resume(app.Key, User));
        Assert.Equal(refused, controller.SetPriority(app.Key, ProcessPriority.Idle, User, confirmed: true));
        Assert.Equal(refused, controller.SetAffinity(app.Key, 1, User, confirmed: true));
        Assert.Equal(refused, controller.SetSpeed(app.Key, SpeedMode.Eco, User, confirmed: true));
        Assert.Equal(refused, controller.KillTree(app.Key, User).Root);

        Assert.DoesNotContain("open", _machine.Log);
        Assert.Equal(7, _machine.Entries.Count);
        Assert.All(_machine.Entries, x => Assert.Equal(refused, x.Result));
    }

    [Fact]
    public void Unconfirmed_action_is_journaled_and_changes_nothing()
    {
        var app = _machine.Add(10, 100);
        _machine.Verdicts[app.Key] = ProtectionVerdict.Confirm(RefusalReason.Explorer);
        var controller = _machine.Controller();

        Assert.Equal(ActionResult.NeedsConfirmation(RefusalReason.Explorer), controller.Kill(app.Key, User));
        Assert.True(_machine.IsAlive(app));
        Assert.Equal(ActionResult.Done, controller.Kill(app.Key, User, confirmed: true));
        Assert.Equal(2, _machine.Entries.Count);
    }

    [Fact]
    public void Reused_pid_means_already_exited()
    {
        var stranger = _machine.Add(10, 200);

        Assert.Equal(ActionResult.AlreadyExited, _machine.Controller().Kill(new ProcessKey(10, 100), User));

        Assert.True(_machine.IsAlive(stranger));
        Assert.Equal(ActionResult.AlreadyExited, Assert.Single(_machine.Entries).Result);
    }

    [Fact]
    public void Lack_of_rights_is_reported_as_is()
    {
        var app = _machine.Add(10, 100);
        app.Answer = ActionResult.AccessDenied;

        Assert.Equal(ActionResult.AccessDenied, _machine.Controller().Kill(app.Key, User));
        Assert.Equal(ActionResult.AccessDenied, Assert.Single(_machine.Entries).Result);
    }

    [Fact]
    public void Empty_affinity_mask_never_reaches_the_system()
    {
        var app = _machine.Add(10, 100);

        Assert.Equal(ActionOutcome.Failed, _machine.Controller().SetAffinity(app.Key, 0, User).Outcome);
        Assert.Equal("journal", string.Join(' ', _machine.Log));
    }

    [Fact]
    public void Suspend_is_recorded_before_it_happens_and_happens_once()
    {
        var app = _machine.Add(10, 100);
        var controller = _machine.Controller();

        Assert.Equal(ActionResult.Done, controller.Suspend(app.Key, User));
        Assert.Equal("policy open store suspend journal", string.Join(' ', _machine.Log));

        Assert.Equal(ActionResult.Done, controller.Suspend(app.Key, User));
        Assert.Equal(1, app.SuspendCount);
        Assert.Equal(1, _machine.Find(app.Key)?.Count);
    }

    [Fact]
    public void Process_resumed_by_someone_else_is_frozen_again()
    {
        var app = _machine.Add(10, 100);
        var controller = _machine.Controller();
        controller.Suspend(app.Key, User);
        app.SuspendCount = 0;

        Assert.Equal(ActionResult.Done, controller.Suspend(app.Key, User));
        Assert.Equal(1, app.SuspendCount);
        Assert.Equal(1, _machine.Find(app.Key)?.Count);

        Assert.Equal(ActionResult.Done, controller.Resume(app.Key, User));
        Assert.Equal(0, app.SuspendCount);
    }

    [Fact]
    public void Half_frozen_process_is_frozen_on_top_and_both_suspensions_are_remembered()
    {
        var app = _machine.Add(10, 100);
        var controller = _machine.Controller();
        controller.Suspend(app.Key, User);
        app.HasLooseThread = true;

        Assert.Equal(ActionResult.Done, controller.Suspend(app.Key, User));
        Assert.Equal(2, app.SuspendCount);
        Assert.Equal(2, _machine.Find(app.Key)?.Count);

        controller.Resume(app.Key, User);
        Assert.Equal(0, app.SuspendCount);
    }

    [Fact]
    public void Failed_second_suspend_keeps_only_what_is_really_there()
    {
        var resumed = _machine.Add(10, 100);
        var half = _machine.Add(11, 100);
        var controller = _machine.Controller();
        controller.Suspend(resumed.Key, User);
        controller.Suspend(half.Key, User);
        resumed.SuspendCount = 0;
        half.HasLooseThread = true;
        resumed.Answer = half.Answer = ActionResult.AccessDenied;

        Assert.Equal(ActionResult.AccessDenied, controller.Suspend(resumed.Key, User));
        Assert.Equal(ActionResult.AccessDenied, controller.Suspend(half.Key, User));

        Assert.Null(_machine.Find(resumed.Key));
        Assert.Equal(1, _machine.Find(half.Key)?.Count);
    }

    [Fact]
    public void Frozen_state_that_cannot_be_checked_is_not_reported_as_done()
    {
        var app = _machine.Add(10, 100);
        var controller = _machine.Controller();
        controller.Suspend(app.Key, User);
        _machine.SnapshotFails = true;

        Assert.Equal(ActionOutcome.Failed, controller.Suspend(app.Key, User).Outcome);
        Assert.Equal(1, app.SuspendCount);
        Assert.Equal(1, _machine.Find(app.Key)?.Count);
    }

    [Fact]
    public void Suspend_without_a_record_does_not_happen()
    {
        var app = _machine.Add(10, 100);
        _machine.StoreFails = true;

        Assert.Equal(ActionOutcome.Failed, _machine.Controller().Suspend(app.Key, User).Outcome);
        Assert.DoesNotContain("suspend", _machine.Log);
    }

    [Fact]
    public void Failed_suspend_leaves_no_record()
    {
        var app = _machine.Add(10, 100);
        app.Answer = ActionResult.AccessDenied;

        Assert.Equal(ActionResult.AccessDenied, _machine.Controller().Suspend(app.Key, User));
        Assert.Null(_machine.Find(app.Key));
    }

    [Fact]
    public void Own_frozen_process_is_resumed_exactly_as_many_times_without_policy()
    {
        var app = _machine.Add(10, 100);
        app.SuspendCount = 4;
        _machine.TrySet(new SuspendedProcess(app.Key, app.Name, 3, DateTime.UtcNow));
        _machine.Verdicts[app.Key] = ProtectionVerdict.Refuse(RefusalReason.Unknown);

        Assert.Equal(ActionResult.Done, _machine.Controller().Resume(app.Key, User));

        Assert.Equal(1, app.SuspendCount);
        Assert.Null(_machine.Find(app.Key));
    }

    [Fact]
    public void Interrupted_resume_keeps_the_rest()
    {
        var app = _machine.Add(10, 100);
        app.Answer = ActionResult.Failed(5);
        app.GoodCalls = 1;
        _machine.TrySet(new SuspendedProcess(app.Key, app.Name, 3, DateTime.UtcNow));

        Assert.Equal(ActionResult.Failed(5), _machine.Controller().Resume(app.Key, User));
        Assert.Equal(2, _machine.Find(app.Key)?.Count);
    }

    [Fact]
    public void Foreign_frozen_process_is_resumed_once()
    {
        var app = _machine.Add(10, 100);
        app.SuspendCount = 2;

        Assert.Equal(ActionResult.Done, _machine.Controller().Resume(app.Key, User));
        Assert.Equal(1, app.SuspendCount);
        Assert.Contains("policy", _machine.Log);
    }

    [Fact]
    public void Gone_or_killed_process_leaves_the_frozen_list()
    {
        var gone = new ProcessKey(10, 100);
        var app = _machine.Add(11, 100);
        _machine.TrySet(new SuspendedProcess(gone, "app.exe", 1, DateTime.UtcNow));
        _machine.TrySet(new SuspendedProcess(app.Key, "app.exe", 1, DateTime.UtcNow));
        var controller = _machine.Controller();

        Assert.Equal(ActionResult.AlreadyExited, controller.Resume(gone, User));
        Assert.Equal(ActionResult.Done, controller.Kill(app.Key, User));
        Assert.Empty(_machine.GetAll());
    }

    [Fact]
    public void Tree_is_closed_from_the_root_down()
    {
        var grandchild = _machine.Add(12, 120, parentPid: 11);
        var child = _machine.Add(11, 110, parentPid: 10);
        var root = _machine.Add(10, 100);
        var stranger = _machine.Add(20, 100);

        // Старше «родителя»: PID 10 раньше носил другой процесс
        var older = _machine.Add(13, 50, parentPid: 10);

        var result = _machine.Controller().KillTree(root.Key, User);

        Assert.Equal(ActionResult.Done, result.Root);
        Assert.Equal("11 12", string.Join(' ', result.Items.Select(x => x.Key.Pid)));
        Assert.Equal("10 11 12", string.Join(' ', _machine.Entries.Select(x => x.Target.Pid)));
        Assert.True(_machine.IsAlive(stranger));
        Assert.True(_machine.IsAlive(older));
        Assert.Equal(1, root.Disposed);
        Assert.Equal(1, child.Disposed);
        Assert.Equal(1, grandchild.Disposed);
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void Protected_process_inside_the_tree_keeps_its_branch(VerdictKind kind)
    {
        var root = _machine.Add(10, 100);
        var guarded = _machine.Add(11, 110, parentPid: 10);
        var under = _machine.Add(12, 120, parentPid: 11);
        var plain = _machine.Add(13, 130, parentPid: 10);
        _machine.Verdicts[guarded.Key] = new ProtectionVerdict(kind, RefusalReason.Shell);
        var controller = _machine.Controller();

        var plan = controller.PlanKillTree(root.Key);
        Assert.Equal("11 13", string.Join(' ', plan.Items.Select(x => x.Key.Pid)));
        Assert.Empty(_machine.Entries);

        var result = controller.KillTree(root.Key, User);

        Assert.Equal("11 13", string.Join(' ', result.Items.Select(x => x.Key.Pid)));
        Assert.Equal(RefusalReason.Shell, result.Items[0].Result.Reason);
        Assert.True(_machine.IsAlive(guarded));
        Assert.True(_machine.IsAlive(under));
        Assert.False(_machine.IsAlive(plain));
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void Untouched_root_saves_the_whole_tree(VerdictKind kind)
    {
        var root = _machine.Add(10, 100);
        var child = _machine.Add(11, 110, parentPid: 10);
        _machine.Verdicts[root.Key] = new ProtectionVerdict(kind, RefusalReason.Explorer);

        Assert.Empty(_machine.Controller().KillTree(root.Key, User).Items);
        Assert.True(_machine.IsAlive(child));
        Assert.DoesNotContain("open", _machine.Log);
    }

    [Fact]
    public void Plan_that_needs_confirmation_still_counts_the_children()
    {
        var root = _machine.Add(10, 100);
        _machine.Add(11, 110, parentPid: 10);
        _machine.Add(12, 120, parentPid: 11);
        _machine.Verdicts[root.Key] = ProtectionVerdict.Confirm(RefusalReason.Impostor);

        var plan = _machine.Controller().PlanKillTree(root.Key);

        Assert.Equal(ProtectionVerdict.Confirm(RefusalReason.Impostor), plan.RootVerdict);
        Assert.Equal("11 12", string.Join(' ', plan.Items.Select(x => x.Key.Pid)));
        Assert.All(plan.Items, x => Assert.True(x.Verdict.Allowed));
    }

    [Fact]
    public void Plan_that_did_not_get_a_yes_is_journaled()
    {
        var refused = _machine.Add(10, 100);
        var asked = _machine.Add(20, 100);
        var gone = new ProcessKey(30, 100);
        _machine.Add(11, 110, parentPid: 10);
        _machine.Verdicts[refused.Key] = ProtectionVerdict.Refuse(RefusalReason.ExplorerTree);
        _machine.Verdicts[asked.Key] = ProtectionVerdict.Confirm(RefusalReason.Impostor);
        var controller = _machine.Controller();

        Assert.Empty(controller.PlanKillTree(refused.Key).Items);
        controller.PlanKillTree(asked.Key);
        controller.PlanKillTree(gone);

        Assert.All(_machine.Entries, x => Assert.Equal((ProcessAction.KillTree, User), (x.Action, x.Initiator)));
        Assert.Equal(
            [
                (refused.Key, ActionResult.Refused(RefusalReason.ExplorerTree)),
                (asked.Key, ActionResult.NeedsConfirmation(RefusalReason.Impostor)),
                (gone, ActionResult.AlreadyExited),
            ],
            _machine.Entries.Select(x => (x.Target, x.Result)));
        Assert.DoesNotContain("open", _machine.Log);
    }

    [Fact]
    public void Impostor_tree_is_closed_only_after_confirmation()
    {
        var fake = _machine.Add(10, 100, name: "svchost.exe");
        var child = _machine.Add(11, 110, parentPid: 10);
        var controller = _machine.Controller(RealPolicy());

        Assert.Equal(ActionResult.NeedsConfirmation(RefusalReason.Impostor), controller.KillTree(fake.Key, User).Root);
        Assert.True(_machine.IsAlive(fake));
        Assert.True(_machine.IsAlive(child));

        var result = controller.KillTree(fake.Key, User, confirmed: true);

        Assert.Equal(ActionResult.Done, result.Root);
        Assert.Equal(ActionResult.Done, Assert.Single(result.Items).Result);
        Assert.False(_machine.IsAlive(fake));
        Assert.False(_machine.IsAlive(child));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explorer_tree_is_never_closed(bool confirmed)
    {
        var explorer = _machine.Add(10, 100, name: "explorer.exe", folder: @"C:\Windows");
        var child = _machine.Add(11, 110, parentPid: 10);

        var result = _machine.Controller(RealPolicy()).KillTree(explorer.Key, User, confirmed);

        Assert.Equal(ActionResult.Refused(RefusalReason.ExplorerTree), result.Root);
        Assert.Empty(result.Items);
        Assert.True(_machine.IsAlive(explorer));
        Assert.True(_machine.IsAlive(child));
    }

    [Fact]
    public void Skipped_console_host_that_left_by_itself_is_not_reported_as_left()
    {
        var root = _machine.Add(10, 100);
        var console = _machine.Add(11, 110, parentPid: 10, name: "conhost.exe");
        _machine.Verdicts[console.Key] = ProtectionVerdict.Confirm(RefusalReason.Shell);
        _machine.Waiting = _ => _machine.Exit(console);

        var result = _machine.Controller().KillTree(root.Key, User);

        Assert.Equal(ActionResult.AlreadyExited, Assert.Single(result.Items).Result);
        Assert.Equal([ActionResult.Done, ActionResult.AlreadyExited], _machine.Entries.Select(x => x.Result));
    }

    [Fact]
    public void Tree_waits_for_everyone_together_and_not_for_long()
    {
        var root = _machine.Add(10, 100);
        var skipped = _machine.Add(11, 110, parentPid: 10);
        var stuck = Enumerable.Range(12, 5).Select(pid => _machine.Add(pid, 120, parentPid: 10)).ToList();
        _machine.Verdicts[skipped.Key] = ProtectionVerdict.Confirm(RefusalReason.Shell);
        root.IsStuck = true;
        stuck.ForEach(x => x.IsStuck = true);
        var started = Stopwatch.GetTimestamp();

        var result = _machine.Controller().KillTree(root.Key, User);

        Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(2));
        Assert.Equal(ActionResult.Done, result.Root);
        Assert.Equal(5, result.Items.Count(x => x.Result == ActionResult.Done));
        Assert.Equal(ActionResult.NeedsConfirmation(RefusalReason.Shell), result.Items.Single(x => x.Key == skipped.Key).Result);
    }

    [Fact]
    public void Process_that_does_not_leave_at_once_is_still_closed()
    {
        var app = _machine.Add(10, 100);
        app.IsStuck = true;
        var started = Stopwatch.GetTimestamp();

        Assert.Equal(ActionResult.Done, _machine.Controller().Kill(app.Key, User));
        Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Children_born_during_the_kill_are_closed_too_but_not_forever()
    {
        var root = _machine.Add(10, 100);
        var pid = 10;
        _machine.Terminated = dead => _machine.Add(++pid, 1000 + pid, dead.Key.Pid);

        var result = _machine.Controller().KillTree(root.Key, User);

        // Последнего закрыть уже не успели, но молчать о нём нельзя
        Assert.Equal("11 12 13 14", string.Join(' ', result.Items.Select(x => x.Key.Pid)));
        Assert.Equal("Done Done Done Failed", string.Join(' ', result.Items.Select(x => x.Result.Outcome)));
        Assert.Equal(ActionOutcome.Failed, _machine.Entries[^1].Result.Outcome);
        Assert.Equal(5, _machine.Captures);
    }

    [Fact]
    public void Tree_of_an_exited_root_does_not_touch_the_new_owner_of_its_pid()
    {
        var stranger = _machine.Add(10, 200);
        var child = _machine.Add(11, 210, parentPid: 10);

        var result = _machine.Controller().KillTree(new ProcessKey(10, 100), User);

        Assert.Equal(ActionResult.AlreadyExited, result.Root);
        Assert.Empty(result.Items);
        Assert.True(_machine.IsAlive(stranger));
        Assert.True(_machine.IsAlive(child));
    }

    [Fact]
    public void Vahter_inside_the_tree_survives_with_the_real_policy()
    {
        var terminal = _machine.Add(10, 100);
        var self = _machine.Add(11, 110, parentPid: 10);

        var result = _machine.Controller(RealPolicy(self.Key.Pid)).KillTree(terminal.Key, User);

        Assert.Equal(ActionResult.Refused(RefusalReason.Self), Assert.Single(result.Items).Result);
        Assert.True(_machine.IsAlive(self));
    }

    private ProtectionPolicy RealPolicy(int selfPid = 9000) =>
        new(_machine, new ProtectionContext(selfPid, 1, @"C:\Windows", @"C:\Program Files", @"C:\ProgramData"));
}
