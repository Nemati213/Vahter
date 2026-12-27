using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class ExitGuardTests : IAsyncDisposable
{
    private readonly FakePlatform _platform = new();
    private readonly FakeDialogs _dialogs = new(true);
    private readonly Notice _notice = new();
    private readonly ExitGuard _guard;

    public ExitGuardTests() => _guard = new ExitGuard(_platform, _platform, _platform, _platform, _dialogs, _notice);

    [Fact]
    public void Window_closes_at_once_when_nobody_is_frozen()
    {
        Assert.True(_guard.CanExitNow);
    }

    [Fact]
    public async Task Exited_processes_are_not_a_reason_to_ask()
    {
        _platform.Freeze((5, "a.exe"));
        _platform.Alive.Clear();

        Assert.False(_guard.CanExitNow);
        Assert.True(await _guard.AskAsync());
        Assert.Empty(_dialogs.ExitMessages);
        Assert.True(_guard.CanExitNow);
    }

    [Fact]
    public async Task Process_resumed_by_another_program_is_not_a_reason_to_ask()
    {
        _platform.FrozenAtUtc = DateTime.UnixEpoch;
        _platform.Freeze((5, "standing.exe"), (6, "running.exe"));
        ShowFrame(suspendedThreads: 1);
        Assert.False(await _guard.AskAsync());
        Assert.Contains("running.exe", Assert.Single(_dialogs.ExitMessages), StringComparison.Ordinal);

        ShowFrame(suspendedThreads: 0);
        Assert.False(await _guard.AskAsync());
        Assert.Contains("standing.exe", _dialogs.ExitMessages[1], StringComparison.Ordinal);
        Assert.DoesNotContain("running.exe", _dialogs.ExitMessages[1], StringComparison.Ordinal);

        // Процесса 5 в кадре нет, но он жив: о нём спросить надо
        void ShowFrame(int suspendedThreads) => _platform.Show(new MonitorFrame(
            DateTime.UtcNow, Tree.Of(Tree.Frozen(6, "running.exe", suspendedThreads)), [], default!, default!));
    }

    [Fact]
    public async Task Everyone_is_resumed_before_the_exit()
    {
        _platform.Freeze((5, "a.exe"), (6, "b.exe"));
        _platform.ResumeAnswers[Tree.Key(6)] = ActionResult.AlreadyExited;
        _dialogs.OnExit = Task.FromResult(ExitAnswer.ResumeAndExit);

        Assert.True(await _guard.AskAsync());
        Assert.Equal(["resume 5", "resume 6"], _platform.Calls);
        Assert.Contains("a.exe, b.exe.", Assert.Single(_dialogs.ExitMessages), StringComparison.Ordinal);
        Assert.False(_notice.IsOpen);
    }

    [Fact]
    public async Task Frozen_ones_can_be_left()
    {
        _platform.Freeze((5, "a.exe"));
        _dialogs.OnExit = Task.FromResult(ExitAnswer.LeaveFrozen);

        Assert.True(await _guard.AskAsync());
        Assert.True(_guard.CanExitNow);
        Assert.Empty(_platform.Calls);
        Assert.Single(_platform.Frozen);
    }

    [Fact]
    public async Task Cancel_keeps_the_window_and_the_next_attempt_asks_again()
    {
        _platform.Freeze((5, "a.exe"));

        Assert.False(await _guard.AskAsync());
        Assert.False(_guard.CanExitNow);
        Assert.False(await _guard.AskAsync());
        Assert.Equal(2, _dialogs.ExitMessages.Count);
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public async Task Failed_resume_keeps_the_window_and_names_the_stuck_one()
    {
        _platform.Freeze((5, "a.exe"), (6, "stuck.exe"));
        _platform.ResumeAnswers[Tree.Key(6)] = ActionResult.AccessDenied;
        _dialogs.OnExit = Task.FromResult(ExitAnswer.ResumeAndExit);

        Assert.False(await _guard.AskAsync());
        Assert.False(_guard.CanExitNow);
        Assert.Equal(InfoBarSeverity.Error, _notice.Severity);
        Assert.Contains("stuck.exe", _notice.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("a.exe", _notice.Message, StringComparison.Ordinal);
        Assert.Contains("refresh", _platform.Calls);

        // В следующий раз речь только о том, кто остался
        Assert.False(await _guard.AskAsync());
        Assert.DoesNotContain("a.exe", _dialogs.ExitMessages[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Second_attempt_does_not_open_a_second_question()
    {
        _platform.Freeze((5, "a.exe"));
        var answer = new TaskCompletionSource<ExitAnswer>();
        _dialogs.OnExit = answer.Task;

        var first = _guard.AskAsync();
        Assert.False(_guard.CanExitNow);
        Assert.False(await _guard.AskAsync());

        answer.SetResult(ExitAnswer.LeaveFrozen);
        Assert.True(await first);
        Assert.Single(_dialogs.ExitMessages);
    }

    [Fact]
    public async Task End_of_the_windows_session_is_never_delayed()
    {
        _platform.Freeze((5, "a.exe"));
        var answer = new TaskCompletionSource<ExitAnswer>();
        _dialogs.OnExit = answer.Task;

        var first = _guard.AskAsync();
        _guard.AllowExit();
        Assert.True(_guard.CanExitNow);

        answer.SetResult(ExitAnswer.Cancel);
        Assert.True(await first);
    }

    [Fact]
    public async Task Only_five_names_are_listed()
    {
        _platform.Freeze([.. Enumerable.Range(1, 7).Select(i => (i, $"p{i}.exe"))]);
        await _guard.AskAsync();

        Assert.Contains("p1.exe, p2.exe, p3.exe, p4.exe, p5.exe и ещё 2.", Assert.Single(_dialogs.ExitMessages), StringComparison.Ordinal);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();
}
