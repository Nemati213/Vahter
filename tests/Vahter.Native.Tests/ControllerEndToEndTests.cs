using Vahter.Core.Actions;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Native.Tests;

/// <summary>Всё настоящее: политика, процессы, снимки, журнал и список замороженных на диске. Подопытных запускает сам тест.</summary>
public sealed class ControllerEndToEndTests : IDisposable
{
    private static readonly ActionInitiator User = ActionInitiator.User;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly TargetFolder _folder = new();
    private readonly NtProcessSnapshotSource _source = new(TimeProvider.System);
    private readonly JsonLinesActionJournal _journal;
    private readonly ProcessController _controller;

    public ControllerEndToEndTests()
    {
        var inspector = new ProcessInspector();
        var context = ProtectionContexts.Create() with { WindowsDirectory = _folder.WindowsDirectory };
        _journal = new JsonLinesActionJournal(Path.Combine(_folder.Root, "journal.jsonl"), TimeProvider.System);
        _controller = new ProcessController(
            new ProtectionPolicy(inspector, context),
            new ProcessAccess(),
            _source,
            inspector,
            _journal,
            OpenStore(),
            TimeProvider.System);
    }

    public void Dispose()
    {
        _source.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void Killed_process_is_already_gone_when_the_answer_comes()
    {
        using var target = TestTargetProcess.Start("--memory", "200");

        Assert.Equal(ActionResult.Done, _controller.Kill(target.Key, User));

        Assert.True(target.HasExited);
        Assert.Equal(ActionResult.AlreadyExited, _controller.Kill(target.Key, User));
        Assert.Equal([ActionOutcome.AlreadyExited, ActionOutcome.Done], _journal.ReadRecent(10).Select(x => x.Result.Outcome));
        Assert.Equal("Vahter.TestTarget.exe", _journal.ReadRecent(10)[1].TargetName);
    }

    [Fact]
    public void Tree_of_three_levels_is_closed_together_with_its_console()
    {
        using var target = TestTargetProcess.Start("--children", "2", "--depth", "2");
        Assert.Equal(6, target.Descendants.Count);

        var plan = _controller.PlanKillTree(target.Key);
        var result = _controller.KillTree(target.Key, User);

        Assert.True(plan.RootVerdict.Allowed);
        Assert.Subset(plan.Items.Select(x => x.Key).ToHashSet(), target.Descendants.ToHashSet());
        Assert.Equal(ActionResult.Done, result.Root);
        Assert.Subset(result.Items.Select(x => x.Key).ToHashSet(), target.Descendants.ToHashSet());

        // conhost спрашивать не надо: он пропал сам, как только закрылась последняя программа в его консоли
        Assert.All(result.Items, x => Assert.True(x.Result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited, x.ToString()));
        Assert.All([target.Key, .. target.Descendants], x => Assert.False(TestTargetProcess.IsAlive(x)));
        Assert.Equal(result.Items.Count + 1, _journal.ReadRecent(100).Count);
    }

    [Fact]
    public void Frozen_process_stands_until_resumed()
    {
        using var target = TestTargetProcess.Start("--ticks");

        Assert.Equal(ActionResult.Done, _controller.Suspend(target.Key, User));
        Assert.True(target.TicksStand());
        Assert.Equal(1, OpenStore().Find(target.Key)?.Count);

        // Изредка Windows сама заводит поток в замороженном процессе. Тогда вторая заморозка нужна, и её надо запомнить
        var expected = Look(target).IsSuspended ? 1 : 2;
        Assert.Equal(ActionResult.Done, _controller.Suspend(target.Key, User));
        Assert.Equal(expected, OpenStore().Find(target.Key)?.Count);

        Assert.Equal(ActionResult.Done, _controller.Resume(target.Key, User));
        Assert.True(target.TicksGrow());
        Assert.Null(OpenStore().Find(target.Key));
    }

    [Fact]
    public void Thread_that_windows_added_to_a_frozen_process_is_frozen_by_the_second_order()
    {
        var name = $@"Local\Vahter.Tests.{Guid.NewGuid():N}";
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        using var target = TestTargetProcess.Start("--ticks", "--pool-wait", name);
        Assert.Equal(ActionResult.Done, _controller.Suspend(target.Key, User));

        signal.Set();
        Assert.True(SpinWait.SpinUntil(() => Look(target) is { IsSuspended: false, SuspendedThreadCount: > 0 }, Patience));

        Assert.Equal(ActionResult.Done, _controller.Suspend(target.Key, User));
        Assert.True(SpinWait.SpinUntil(() => Look(target).IsSuspended, Patience));
        Assert.Equal(2, OpenStore().Find(target.Key)?.Count);

        // Одной разморозки человеку должно хватить, сколько бы приостановок ни накопилось
        Assert.Equal(ActionResult.Done, _controller.Resume(target.Key, User));
        Assert.True(target.TicksGrow());
        Assert.Equal(0, Look(target).SuspendedThreadCount);
        Assert.Null(OpenStore().Find(target.Key));
    }

    [Fact]
    public void Process_resumed_by_another_program_is_frozen_again()
    {
        using var target = TestTargetProcess.Start("--ticks");
        _controller.Suspend(target.Key, User);
        Assert.NotEqual(FreezeState.ResumedOutside, Judge());
        using (var other = new ProcessAccess().OpenVerified(target.Key, ProcessRights.SuspendResume))
            other!.Resume();
        Assert.True(target.TicksGrow());

        // Запись осталась, а процесс работает: верить надо снимку
        Assert.Equal(FreezeState.ResumedOutside, Judge());

        Assert.Equal(ActionResult.Done, _controller.Suspend(target.Key, User));
        Assert.True(target.TicksStand());
        Assert.Equal(1, OpenStore().Find(target.Key)?.Count);

        Assert.Equal(ActionResult.Done, _controller.Resume(target.Key, User));
        Assert.True(target.TicksGrow());

        // Будто снимок сделан через минуту: первые секунды после заморозки он ничего не доказывает
        FreezeState? Judge() =>
            OpenStore().Find(target.Key) is { } record ? record.Judge(Look(target), record.SuspendedAtUtc.AddMinutes(1)) : null;
    }

    [Theory]
    [InlineData(@"Windows\System32", "svchost.exe", RefusalReason.ServiceHost)]
    [InlineData(@"Windows\System32", "csrss.exe", RefusalReason.Critical)]
    [InlineData("Windows", "explorer.exe", RefusalReason.ExplorerTree)]
    public void System_process_tree_survives_even_a_confirmed_order(string directory, string name, RefusalReason reason)
    {
        using var target = TestTargetProcess.StartFile(_folder.AddTarget(directory, name), "--children", "1");

        Assert.Equal(ActionResult.Refused(reason), _controller.KillTree(target.Key, User, confirmed: true).Root);
        Assert.Equal(ActionOutcome.Refused, _controller.Suspend(target.Key, User, confirmed: true).Outcome);

        Assert.Empty(OpenStore().GetAll());
        Assert.All([target.Key, .. target.Descendants], x => Assert.True(TestTargetProcess.IsAlive(x)));
        Assert.All(_source.Capture().Processes.Where(x => x.Key == target.Key), x => Assert.False(x.IsSuspended));
        Assert.All(_journal.ReadRecent(10), x => Assert.Equal((name, ActionOutcome.Refused), (x.TargetName, x.Result.Outcome)));
    }

    [Fact]
    public void Impostor_tree_is_closed_only_after_confirmation()
    {
        using var target = TestTargetProcess.StartFile(_folder.AddTarget("Fake", "sihost.exe"), "--children", "1");
        var child = Assert.Single(target.Descendants);
        var question = ActionResult.NeedsConfirmation(RefusalReason.Impostor);

        Assert.Equal(question, _controller.KillTree(target.Key, User).Root);
        Assert.True(TestTargetProcess.IsAlive(target.Key));
        Assert.Contains(_controller.PlanKillTree(target.Key).Items, x => x.Key == child);

        var result = _controller.KillTree(target.Key, User, confirmed: true);

        Assert.Equal(ActionResult.Done, result.Root);
        Assert.True(target.HasExited);

        // Ребёнок тоже назван системным именем, а подтверждали только корень
        Assert.Equal(question, result.Items.Single(x => x.Key == child).Result);
        Assert.True(TestTargetProcess.IsAlive(child));
        Assert.Equal(ActionResult.Done, _controller.KillTree(child, User, confirmed: true).Root);
        Assert.False(TestTargetProcess.IsAlive(child));
    }

    private ProcessSample Look(TestTargetProcess target) => _source.Capture().Processes.Single(x => x.Key == target.Key);

    private JsonSuspendedProcessStore OpenStore() => new(Path.Combine(_folder.Root, "suspended.json"));
}
