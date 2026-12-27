using System.Diagnostics;
using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Windows.Win32.System.Threading;

namespace Vahter.Native.Tests;

/// <summary>Действия только над подопытным, которого запустил сам тест.</summary>
public sealed class ProcessAccessTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly ProcessAccess _access = new();

    [Fact]
    public void Terminate_closes_process_and_second_attempt_says_already_exited()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.Terminate | ProcessRights.SuspendResume | ProcessRights.SetInformation);

        Assert.Equal(ActionResult.Done, process.Terminate());
        Assert.True(target.WaitForExit(Patience));

        Assert.Equal(ActionResult.AlreadyExited, process.Terminate());
        Assert.Equal(ActionResult.AlreadyExited, process.Suspend());
        Assert.Equal(ActionResult.AlreadyExited, process.SetPriority(ProcessPriority.Idle));
        Assert.Null(process.GetPriority());
        Assert.Null(process.GetAffinity());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Exit_is_awaited_even_without_the_right_to_wait(bool canWait)
    {
        using var target = TestTargetProcess.Start();
        using var process = canWait ? Open(target, ProcessRights.Terminate) : OpenWithoutWaiting(target);

        Assert.False(process.WaitForExit(TimeSpan.FromMilliseconds(50)));
        Assert.Equal(ActionResult.Done, process.Terminate());

        Assert.True(process.WaitForExit(Patience));
        Assert.True(target.HasExited);
        Assert.True(process.WaitForExit(TimeSpan.Zero));
    }

    [Fact]
    public void Exited_process_is_not_opened_even_while_its_handle_is_alive()
    {
        using var target = TestTargetProcess.Start();
        using (var process = Open(target, ProcessRights.Terminate))
            process.Terminate();
        Assert.True(target.WaitForExit(Patience));

        // Дескриптор внутри TestTargetProcess ещё держит этот PID
        Assert.Null(_access.OpenVerified(target.Key, ProcessRights.Terminate));
    }

    [Fact]
    public void Wrong_identity_is_not_opened_and_process_stays_alive()
    {
        using var target = TestTargetProcess.Start();

        Assert.Null(_access.OpenVerified(target.Key with { CreateTime = target.CreateTime + 1 }, ProcessRights.Terminate));
        // Windows откроет по такому PID того же подопытного
        Assert.Null(_access.OpenVerified(target.Key with { Pid = target.Pid + 1 }, ProcessRights.Terminate));
        Assert.Null(_access.OpenVerified(new ProcessKey(0, 0), ProcessRights.None));
        Assert.Null(_access.OpenVerified(new ProcessKey(-target.Pid, target.CreateTime), ProcessRights.None));
        Assert.True(TestTargetProcess.IsAlive(target.Key));
    }

    [Fact]
    public void Suspend_is_counted_and_needs_as_many_resumes()
    {
        using var source = new NtProcessSnapshotSource(TimeProvider.System);
        using var target = TestTargetProcess.Start("--ticks");
        using var process = Open(target, ProcessRights.SuspendResume);
        Assert.True(target.TicksGrow());
        Assert.False(IsSuspended(source, target.Key));

        Assert.Equal(ActionResult.Done, process.Suspend());
        Assert.True(SpinWait.SpinUntil(() => IsSuspended(source, target.Key), Patience));
        Assert.True(target.TicksStand());

        Assert.Equal(ActionResult.Done, process.Suspend());
        Assert.Equal(ActionResult.Done, process.Resume());
        Assert.True(target.TicksStand());

        // Не IsSuspended: за это время Windows могла завести в процессе новый поток, а он не приостановлен
        Assert.NotEqual(0, CountSuspendedThreads(source, target.Key));

        Assert.Equal(ActionResult.Done, process.Resume());
        Assert.True(target.TicksGrow());
        Assert.Equal(0, CountSuspendedThreads(source, target.Key));
    }

    [Fact]
    public void Suspended_process_can_be_terminated()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.SuspendResume | ProcessRights.Terminate);

        Assert.Equal(ActionResult.Done, process.Suspend());
        Assert.Equal(ActionResult.Done, process.Terminate());

        Assert.True(target.WaitForExit(Patience));
    }

    [Theory]
    [InlineData(ProcessPriority.Idle, ProcessPriorityClass.Idle)]
    [InlineData(ProcessPriority.BelowNormal, ProcessPriorityClass.BelowNormal)]
    [InlineData(ProcessPriority.AboveNormal, ProcessPriorityClass.AboveNormal)]
    [InlineData(ProcessPriority.High, ProcessPriorityClass.High)]
    public void Priority_is_changed(ProcessPriority priority, ProcessPriorityClass expected)
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.SetInformation);

        Assert.Equal(ActionResult.Done, process.SetPriority(priority));

        Assert.Equal(priority, process.GetPriority());
        using var seen = Process.GetProcessById(target.Pid);
        Assert.Equal(expected, seen.PriorityClass);
    }

    [Fact]
    public void Unknown_priority_is_refused_and_nothing_changes()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.SetInformation);
        var before = process.GetPriority();

        Assert.Equal(ActionOutcome.Failed, process.SetPriority((ProcessPriority)99).Outcome);

        Assert.NotNull(before);
        Assert.Equal(before, process.GetPriority());
    }

    [Fact]
    public void Affinity_is_changed_only_within_system_mask()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.SetInformation);
        var before = Assert.NotNull(process.GetAffinity());
        var firstCore = before.SystemMask & (~before.SystemMask + 1);

        Assert.Equal(ActionResult.Done, process.SetAffinity(firstCore));
        Assert.Equal(before with { ProcessMask = firstCore }, process.GetAffinity());

        Assert.Equal(ActionOutcome.Failed, process.SetAffinity(0).Outcome);
        if (before.SystemMask != ulong.MaxValue)
            Assert.Equal(ActionOutcome.Failed, process.SetAffinity(ulong.MaxValue).Outcome);
        Assert.Equal(firstCore, process.GetAffinity()?.ProcessMask);
    }

    [Fact]
    public void Speed_is_changed_and_read_back()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.SetInformation);
        Assert.Equal(SpeedMode.Auto, process.GetSpeed());

        foreach (var mode in new[] { SpeedMode.Eco, SpeedMode.Full, SpeedMode.Eco, SpeedMode.Auto })
        {
            Assert.Equal(ActionResult.Done, process.SetSpeed(mode));
            Assert.Equal(mode, process.GetSpeed());
        }

        Assert.Equal(ActionOutcome.Failed, process.SetSpeed((SpeedMode)9).Outcome);
        Assert.Equal(SpeedMode.Auto, process.GetSpeed());

        // Читать можно и без права менять: так режим узнаётся до переключения
        using var limited = Open(target, ProcessRights.None);
        Assert.Equal(SpeedMode.Auto, limited.GetSpeed());
    }

    [Fact]
    public void Action_without_requested_right_is_denied()
    {
        using var target = TestTargetProcess.Start();
        using var process = Open(target, ProcessRights.None);

        AssertEverythingDenied(process);
        Assert.True(TestTargetProcess.IsAlive(target.Key));
    }

    [Fact]
    public void Process_that_windows_did_not_open_denies_everything()
    {
        using var process = new VerifiedProcess(new ProcessKey(1, 1), handle: null);

        AssertEverythingDenied(process);
        Assert.Null(process.GetPriority());
        Assert.Null(process.GetAffinity());
        Assert.False(process.WaitForExit(TimeSpan.Zero));
    }

    private IVerifiedProcess Open(TestTargetProcess target, ProcessRights rights)
    {
        var process = _access.OpenVerified(target.Key, rights);
        Assert.NotNull(process);
        Assert.Equal(target.Key, process.Key);
        return process;
    }

    private static VerifiedProcess OpenWithoutWaiting(TestTargetProcess target)
    {
        Assert.Equal(
            OpenStatus.Verified, ProcessHandles.Open(target.Key, PROCESS_ACCESS_RIGHTS.PROCESS_TERMINATE, out var handle));
        return new VerifiedProcess(target.Key, handle);
    }

    private static void AssertEverythingDenied(IVerifiedProcess process)
    {
        Assert.Equal(ActionResult.AccessDenied, process.Terminate());
        Assert.Equal(ActionResult.AccessDenied, process.Suspend());
        Assert.Equal(ActionResult.AccessDenied, process.Resume());
        Assert.Equal(ActionResult.AccessDenied, process.SetPriority(ProcessPriority.Normal));
        Assert.Equal(ActionResult.AccessDenied, process.SetAffinity(1));
        Assert.Equal(ActionResult.AccessDenied, process.SetSpeed(SpeedMode.Eco));
    }

    private static bool IsSuspended(NtProcessSnapshotSource source, ProcessKey key) =>
        source.Capture().Processes.Single(p => p.Key == key).IsSuspended;

    private static int CountSuspendedThreads(NtProcessSnapshotSource source, ProcessKey key) =>
        source.Capture().Processes.Single(p => p.Key == key).SuspendedThreadCount;
}
