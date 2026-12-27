using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Actions;
using Vahter.Core.Protection;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class CoresTests : IAsyncDisposable
{
    private readonly FakePlatform _platform = new();
    private readonly Notice _notice = new();

    [Fact]
    public void Boxes_follow_the_mask_and_back()
    {
        // В системе нет процессора 2: номера берутся из маски, а не по порядку
        var cores = new CoresViewModel("a.exe", new AffinityInfo(0b0010, 0b1011));

        Assert.Equal(["ЦП 0", "ЦП 1", "ЦП 3"], cores.Cores.Select(core => core.Text));
        Assert.Equal([false, true, false], cores.Cores.Select(core => core.IsSelected));
        Assert.Equal("Выбрано 1 из 3", cores.CountText);
        Assert.Null(cores.AreAllSelected);

        cores.Cores[2].IsSelected = true;
        Assert.Equal(0b1010UL, cores.Mask);
    }

    [Theory]
    [InlineData(1UL, 1)]
    [InlineData(ulong.MaxValue, 64)]
    public void One_and_sixty_four_processors_work(ulong system, int count)
    {
        var cores = new CoresViewModel("a.exe", new AffinityInfo(system, system));

        Assert.Equal(count, cores.Cores.Count);
        Assert.Equal(system, cores.Mask);
        Assert.True(cores.AreAllSelected);
    }

    [Fact]
    public void All_box_fills_a_partial_choice_and_then_clears_it()
    {
        var cores = new CoresViewModel("a.exe", new AffinityInfo(0b01, 0b11));

        cores.ToggleAllCommand.Execute(null);
        Assert.Equal((true, 0b11UL), (cores.AreAllSelected, cores.Mask));

        cores.ToggleAllCommand.Execute(null);
        Assert.Equal((false, 0UL), (cores.AreAllSelected, cores.Mask));
    }

    [Fact]
    public void Empty_choice_cannot_be_applied_and_says_why()
    {
        var cores = new CoresViewModel("a.exe", new AffinityInfo(0b01, 0b11));
        var changed = new List<string?>();
        cores.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        cores.Cores[0].IsSelected = false;

        Assert.False(cores.CanApply);
        Assert.Contains("Отметьте хотя бы одно ядро", cores.CountText, StringComparison.Ordinal);
        Assert.Contains(string.Empty, changed);
    }

    [Fact]
    public async Task Chosen_mask_goes_to_the_controller()
    {
        Alive(new AffinityInfo(0b11, 0b11));
        var dialogs = new FakeDialogs(true) { OnCores = cores => cores.Cores[0].IsSelected = false };
        await ChooseAsync(dialogs);

        Assert.Equal(["cores 5 2 False", "refresh"], _platform.Calls);
        Assert.Equal(ProcessRights.None, _platform.AskedRights);
        Assert.Equal(InfoBarSeverity.Success, _notice.Severity);
    }

    [Fact]
    public async Task Nothing_changes_when_the_person_cancels()
    {
        Alive(new AffinityInfo(0b11, 0b11));
        await ChooseAsync(new FakeDialogs(false));

        Assert.Empty(_platform.Calls);
        Assert.False(_notice.IsOpen);
    }

    [Theory]
    [InlineData(true, "не удалось узнать")]
    [InlineData(false, "уже завершился")]
    public async Task Unknown_cores_give_a_message_instead_of_the_dialog(bool isAlive, string expected)
    {
        if (isAlive)
            Alive(null);
        var dialogs = new FakeDialogs(true);
        await ChooseAsync(dialogs);

        Assert.Null(dialogs.Cores);
        Assert.Empty(_platform.Calls);
        Assert.Contains(expected, _notice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusal_is_shown_as_human_text()
    {
        Alive(new AffinityInfo(1, 1));
        _platform.Answer = ActionResult.Refused(RefusalReason.Shell);
        await ChooseAsync(new FakeDialogs(true));

        Assert.Contains("<Shell>", _notice.Message, StringComparison.Ordinal);
        Assert.Equal(InfoBarSeverity.Warning, _notice.Severity);
    }

    [Fact]
    public async Task Confirmation_is_asked_with_the_reason_and_then_repeated()
    {
        Alive(new AffinityInfo(1, 1));
        _platform.Answer = ActionResult.NeedsConfirmation(RefusalReason.Explorer);
        var dialogs = new FakeDialogs(true);
        await ChooseAsync(dialogs);

        Assert.Equal("<Explorer>", Assert.Single(dialogs.Asked).Message);
        Assert.Equal(["cores 5 1 False", "cores 5 1 True", "refresh"], _platform.Calls);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private void Alive(AffinityInfo? affinity) =>
        _platform.Alive[Tree.Key(5)] = new FakeProcess(Tree.Key(5)) { Affinity = affinity };

    private Task ChooseAsync(FakeDialogs dialogs) =>
        new ProcessActions(_platform, _platform, _platform, _platform, _platform.Service, _platform.Eco, dialogs, _notice, reason => $"<{reason}>")
            .ChooseCoresAsync(Tree.Key(5), "a.exe");
}
