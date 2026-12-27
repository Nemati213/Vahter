using System.Globalization;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Ipc;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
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
        Assert.Equal(dialogs.Asked[0].Path, dialogs.Asked[1].Path);
    }

    [Fact]
    public async Task Eco_mode_is_told_in_words_for_every_end()
    {
        _platform.Paths[Tree.Key(5)] = @"C:\Apps\a.exe";
        Show();
        var actions = Actions(new FakeDialogs(true));

        await actions.TurnEcoAsync("a", "a.exe", isOn: true);
        Assert.Equal(["speed 5 Eco", "speed 6 Eco", "refresh"], _platform.Calls);
        Assert.Equal((InfoBarSeverity.Success, Format.Text(Strings.EcoOn, "a.exe")), (_notice.Severity, _notice.Message));
        await actions.TurnEcoAsync("a", "a.exe", isOn: false);
        Assert.Equal((InfoBarSeverity.Success, Format.Text(Strings.EcoOff, "a.exe")), (_notice.Severity, _notice.Message));

        // Программа послушалась, а запущенная ею от администратора нет
        _platform.SpeedAnswers[Tree.Key(6)] = ActionResult.AccessDenied;
        await actions.TurnEcoAsync("a", "a.exe", isOn: true);
        Assert.Equal((InfoBarSeverity.Warning, Format.Text(Strings.EcoOnPartly, "a.exe", 1)), (_notice.Severity, _notice.Message));
        await actions.TurnEcoAsync("a", "a.exe", isOn: false);

        _platform.SpeedAnswers[Tree.Key(5)] = ActionResult.AccessDenied;
        await actions.TurnEcoAsync("a", "a.exe", isOn: true);
        Assert.Equal(Format.Text(Strings.EcoDenied, "a.exe"), _notice.Message);
        Assert.Empty(_platform.Rules.Rules.EcoPrograms);

        _platform.SpeedAnswers[Tree.Key(5)] = ActionResult.Refused(RefusalReason.Critical);
        await actions.TurnEcoAsync("a", "a.exe", isOn: true);
        Assert.Contains("<Critical>", _notice.Message, StringComparison.Ordinal);

        _platform.Rules.IsRefused = true;
        await actions.TurnEcoAsync("a", "a.exe", isOn: true);
        Assert.Equal(Strings.RulesNotSaved, _notice.Message);
        await actions.TurnEcoAsync("нет такой", "a.exe", isOn: true);
        Assert.Equal(Format.Text(Strings.AlreadyExited, "a.exe"), _notice.Message);

        void Show()
        {
            var tree = Tree.Of((5, 0, "a.exe", 1), (6, 5, "b.exe", 1));
            _platform.Show(new MonitorFrame(DateTime.UtcNow, tree,
                [new ProgramSummary { Id = "a", ImageName = "a.exe", Roots = [Tree.Key(5)], ProcessCount = 2, Total = tree.Roots[0].Subtree }],
                new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
        }
    }

    [Fact]
    public async Task Nothing_happens_without_consent()
    {
        await Actions(new FakeDialogs(false)).KillAsync(Tree.Key(5), "a.exe");
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public async Task Path_tells_apart_programs_with_the_same_name()
    {
        _platform.Paths[Tree.Key(5)] = @"C:\Program Files\Good\a.exe";
        var dialogs = new FakeDialogs(false);
        var actions = Actions(dialogs);
        await actions.KillAsync(Tree.Key(5), "a.exe");
        await actions.KillAsync(Tree.Key(6), "a.exe");

        Assert.Equal(@"C:\Program Files\Good\a.exe", dialogs.Asked[0].Path?.Text);
        Assert.Equal(new PathLine(null), dialogs.Asked[1].Path);
        Assert.Contains("неизвестен", dialogs.Asked[1].Path?.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_path_is_cut_in_the_middle()
    {
        var full = @"C:\Users\" + new string('x', 200) + @"\bin\a.exe";
        var line = new PathLine(full);

        Assert.Equal(72, line.Text.Length);
        Assert.StartsWith(@"C:\Users\", line.Text, StringComparison.Ordinal);
        Assert.Contains("…", line.Text, StringComparison.Ordinal);
        Assert.EndsWith(@"\bin\a.exe", line.Text, StringComparison.Ordinal);
        Assert.Equal(full, line.Full);
    }

    [Fact]
    public async Task Lonely_process_can_be_closed_as_a_tree()
    {
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Allow, []);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillTreeAsync([Tree.Key(5)], "a.exe");

        Assert.Equal("Закроется 1 процесс. Несохранённые данные пропадут.", Assert.Single(dialogs.Asked).Message);
        Assert.Equal(InfoBarSeverity.Success, _notice.Severity);
        Assert.Equal("Закрыт 1 процесс", _notice.Message);
    }

    [Fact]
    public async Task Root_that_stayed_is_not_reported_as_success()
    {
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Allow, []);
        _platform.RootAnswer = ActionResult.AccessDenied;
        await Actions(new FakeDialogs(true)).KillTreeAsync([Tree.Key(5)], "a.exe");

        Assert.Equal(InfoBarSeverity.Error, _notice.Severity);
        Assert.StartsWith("a.exe: нужны права администратора", _notice.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ServiceError.Unavailable, false, nameof(Strings.AccessDenied))]
    [InlineData(null, false, nameof(Strings.AccessDeniedServiceOff))]
    [InlineData(null, true, nameof(Strings.AccessDeniedForService))]
    public async Task Denied_action_tells_whether_the_service_could_help(ServiceError? error, bool isAllowed, string expected)
    {
        _platform.Service.Error = error;
        _platform.Service.ActionsEnabled = isAllowed;
        _platform.Answer = ActionResult.AccessDenied;
        await Actions(new FakeDialogs(true)).KillAsync(Tree.Key(5), "a.exe");

        Assert.Equal(InfoBarSeverity.Error, _notice.Severity);
        Assert.Equal(Format.Text(Strings.ResourceManager.GetString(expected, CultureInfo.InvariantCulture)!, "a.exe"), _notice.Message);
    }

    [Fact]
    public async Task Refused_root_refuses_the_whole_tree_without_a_question()
    {
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Refuse(RefusalReason.ExplorerTree), []);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillTreeAsync([Tree.Key(5)], "a.exe");

        Assert.Empty(dialogs.Asked);
        Assert.Empty(_platform.Calls);
        Assert.Contains("<ExplorerTree>", _notice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Root_that_needs_consent_is_asked_with_the_reason_and_closed_as_confirmed()
    {
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Confirm(RefusalReason.Ancestor),
            [new TreePlanItem(Tree.Key(6), "b.exe", ProtectionVerdict.Allow)]);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillTreeAsync([Tree.Key(5)], "a.exe");

        var message = Assert.Single(dialogs.Asked).Message;
        Assert.Contains("<Ancestor>", message, StringComparison.Ordinal);
        Assert.Contains("2 процесса", message, StringComparison.Ordinal);
        Assert.Equal(["killtree 5 True", "refresh"], _platform.Calls);
        Assert.Equal(InfoBarSeverity.Success, _notice.Severity);
    }

    [Fact]
    public async Task Tree_is_planned_first_and_skipped_ones_are_counted()
    {
        _platform.Paths[Tree.Key(7)] = @"C:\Apps\svc.exe";
        _platform.Plan = new TreePlan(Tree.Key(5), ProtectionVerdict.Allow,
        [
            new TreePlanItem(Tree.Key(6), "b.exe", ProtectionVerdict.Allow),
            new TreePlanItem(Tree.Key(7), "svc.exe", ProtectionVerdict.Refuse(RefusalReason.Service)),
        ]);
        var dialogs = new FakeDialogs(true);
        await Actions(dialogs).KillTreeAsync([Tree.Key(5)], "a.exe");

        var question = Assert.Single(dialogs.Asked);
        Assert.Contains("2 процесса", question.Message, StringComparison.Ordinal);
        Assert.Contains("Будет пропущен 1 процесс.", question.Message, StringComparison.Ordinal);
        Assert.Contains("<Service>", question.Details![0].Text, StringComparison.Ordinal);
        Assert.Equal(@"C:\Apps\svc.exe", question.Details[0].Path.Full);
        Assert.Equal(3, question.Details.Count);
        Assert.Equal(["killtree 5 False", "refresh"], _platform.Calls);
        Assert.Contains("svc.exe", _notice.Message, StringComparison.Ordinal);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private ProcessActions Actions(FakeDialogs dialogs) =>
        new(_platform, _platform, _platform, _platform, _platform.Service, _platform.Eco, dialogs, _notice, reason => $"<{reason}>");
}
