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

        Assert.Equal("policy open kill journal", string.Join(' ', _machine.Log));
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
        Assert.Equal(refused, controller.KillTree(app.Key, User).Root);

        Assert.DoesNotContain("open", _machine.Log);
        Assert.Equal(6, _machine.Entries.Count);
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
    public void Children_born_during_the_kill_are_closed_too_but_not_forever()
    {
        var root = _machine.Add(10, 100);
        var pid = 10;
        _machine.Terminated = dead => _machine.Add(++pid, 1000 + pid, dead.Key.Pid);

        var result = _machine.Controller().KillTree(root.Key, User);

        Assert.Equal("11 12 13", string.Join(' ', result.Items.Select(x => x.Key.Pid)));
        Assert.Equal(4, _machine.Captures);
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
        var context = new ProtectionContext(self.Key.Pid, 1, @"C:\Windows", @"C:\Program Files", @"C:\ProgramData");

        var result = _machine.Controller(new ProtectionPolicy(_machine, context)).KillTree(terminal.Key, User);

        Assert.Equal(ActionResult.Refused(RefusalReason.Self), Assert.Single(result.Items).Result);
        Assert.True(_machine.IsAlive(self));
    }
}
