using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Protection;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class ProcessActionsTests : IAsyncDisposable
{
    private readonly FakePlatform _platform = new();
    private readonly Notice _notice = new();

    [Fact]
    public async Task Refusal_is_shown_as_human_text()
    {
        _platform.Answer = ActionResult.Refused(RefusalReason.Critical);
        await Actions(new FakeDialogs(true)).KillAsync(Tree.Key(5), "a.exe");

        Assert.Equal(["kill 5 False", "refresh"], _platform.Calls);
        Assert.Contains("<Critical>", _notice.Message, StringComparison.Ordinal);
        Assert.Equal(InfoBarSeverity.Warning, _notice.Severity);
    }

    [Fact]
    public async Task Confirmation_is_asked_with_the_reason_and_then_repeated()
    {
        _platform.Answer = ActionResult.NeedsConfirmation(RefusalReason.Explorer);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillAsync(Tree.Key(5), "a.exe");

        Assert.Equal(["kill 5 False", "kill 5 True", "refresh"], _platform.Calls);
        Assert.Equal("<Explorer>", dialogs.Asked[1].Message);
        Assert.True(dialogs.Asked[1].IsDangerous);
    }

    [Fact]
    public async Task Nothing_happens_without_consent()
    {
        await Actions(new FakeDialogs(false)).KillAsync(Tree.Key(5), "a.exe");
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public async Task Tree_is_planned_first_and_skipped_ones_are_counted()
    {
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Allow,
        [
            new TreePlanItem(Tree.Key(5), "a.exe", ProtectionVerdict.Allow),
            new TreePlanItem(Tree.Key(6), "b.exe", ProtectionVerdict.Allow),
            new TreePlanItem(Tree.Key(7), "svc.exe", ProtectionVerdict.Refuse(RefusalReason.Service)),
        ]);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillTreeAsync([Tree.Key(5)], "a.exe");

        var question = Assert.Single(dialogs.Asked);
        Assert.Contains("2 процесса", question.Message, StringComparison.Ordinal);
        Assert.Contains("1 процесс", question.Message, StringComparison.Ordinal);
        Assert.Contains("<Service>", question.Details![0], StringComparison.Ordinal);
        Assert.Equal(["killtree 5", "refresh"], _platform.Calls);
        Assert.Contains("svc.exe", _notice.Message, StringComparison.Ordinal);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private ProcessActions Actions(FakeDialogs dialogs) =>
        new(_platform, _platform, dialogs, _notice, reason => $"<{reason}>");
}
