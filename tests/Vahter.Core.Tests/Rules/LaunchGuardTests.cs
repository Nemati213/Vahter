using Vahter.Core.Actions;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

public sealed class LaunchGuardTests : IAsyncDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);
    private static readonly TimeSpan Young = TimeSpan.Zero;

    private readonly Machine _machine = new();
    private readonly List<RuleTrigger> _finished = [];
    private LaunchGuard _guard;

    public LaunchGuardTests()
    {
        _machine.Rules = new RuleSet(false, []).With(Machine.Ban(Machine.Editor));
        _guard = CreateGuard();
    }

    public async ValueTask DisposeAsync()
    {
        await _guard.DisposeAsync();
        await _machine.DisposeAsync();
    }

    [Fact]
    public async Task New_launch_is_closed_at_once_and_written_down()
    {
        await ShowAsync();
        var key = _machine.Run(1, Machine.Editor, 1, Young);
        await ShowAsync();

        Assert.Equal([(key, ActionInitiator.Rule("запрет editor.exe"), false)], _machine.Killed);
        var record = Assert.Single(_machine.Log);
        Assert.Equal([record], _finished);
        Assert.Equal(new RuleTrigger
        {
            AtUtc = record.AtUtc,
            ProgramName = "editor.exe",
            ProgramPath = Machine.Editor,
            PrivateBytes = Machine.Gigabytes(1),
            WorkingSetBytes = Machine.Gigabytes(0.5),
            Reaction = RuleReaction.Close,
            Step = RuleStep.Closed,
            Launch = new LaunchNote(),
        }, record);
    }

    [Fact]
    public async Task Open_program_is_left_alone_when_vahter_starts_and_when_the_ban_appears()
    {
        // Запрет уже был, а Vahter только что запустился
        _machine.Run(1, Machine.Editor, 1, Old);
        await ShowAsync();
        await ShowAsync();

        // Запрет появился, когда программа уже работала
        _machine.Run(2, @"C:\game.exe", 1, Young);
        await ShowAsync();
        _machine.Rules = _machine.Rules.With(Machine.Ban(@"C:\game.exe"));
        await ShowAsync();
        Assert.Empty(_machine.Killed);

        // А второй её запуск уже новый
        _machine.Run(3, @"C:\game.exe", 1, Young);
        await ShowAsync();
        Assert.Equal(3, Assert.Single(_machine.Killed).Root.Pid);
    }

    [Fact]
    public async Task Tabs_of_an_open_browser_are_not_new_launches()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Run(2, @"C:\Apps\Editor\helper.exe", 1, TimeSpan.FromHours(1), parent: 1);
        await ShowAsync();
        _machine.Run(3, Machine.Editor, 1, Young, parent: 1);
        _machine.Run(4, Machine.Editor, 1, Young, parent: 2);
        await ShowAsync();

        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public async Task New_tree_is_closed_once_from_its_top_and_the_opener_is_named()
    {
        _machine.Run(1, @"C:\Windows\explorer.exe", 1, Old);
        _machine.Run(2, @"C:\launcher.exe", 1, Old - TimeSpan.FromHours(1), parent: 1);
        await ShowAsync();
        _machine.Run(3, Machine.Editor, 1, Young, parent: 2);
        _machine.Run(4, Machine.Editor, 1, Young, parent: 3);
        await ShowAsync();

        // Открывшую её программу не трогают: запрещали не её
        Assert.Equal(3, Assert.Single(_machine.Killed).Root.Pid);
        Assert.Equal("launcher.exe", Assert.Single(_finished).Launch!.StartedBy);

        _machine.Time.Advance(LaunchGuard.Quiet);
        _machine.Run(5, Machine.Editor, 1, Young, parent: 1);
        await ShowAsync();
        Assert.Null(_finished[1].Launch!.StartedBy);
    }

    [Fact]
    public async Task Switched_off_and_lifted_bans_close_nobody()
    {
        _machine.Rules = new RuleSet(false, []).With(Machine.Ban(Machine.Editor, isOn: false));
        Assert.False(_guard.IsNeeded);
        await ShowAsync();
        _machine.Run(1, Machine.Editor, 1, Young);
        await ShowAsync();

        // Включили: открытую не трогают, хотя запущена она только что
        _machine.Rules = new RuleSet(false, []).With(Machine.Ban(Machine.Editor));
        Assert.True(_guard.IsNeeded);
        await ShowAsync();
        await ShowAsync();

        _machine.Rules = _machine.Rules.Without(Machine.Ban(Machine.Editor).Key);
        _machine.Run(2, Machine.Editor, 1, Young);
        await ShowAsync();
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public async Task Ban_survives_an_update_and_does_not_touch_a_namesake()
    {
        _machine.Rules = new RuleSet(false, []).With(Machine.Ban(@"C:\Apps\Chat\1.0.5\chat.exe"));
        await ShowAsync();
        _machine.Run(1, @"C:\Apps\Chat\1.0.6\chat.exe", 1, Young);
        _machine.Run(2, @"D:\Other\chat.exe", 1, Young);
        await ShowAsync();

        Assert.Equal(1, Assert.Single(_machine.Killed).Root.Pid);
    }

    [Fact]
    public async Task Program_that_worked_while_nobody_looked_is_not_new()
    {
        // Кадров не было десять минут: в программе уже может быть несохранённое
        await ShowAsync();
        _machine.Run(1, Machine.Editor, 1, Young);
        _machine.Time.Advance(TimeSpan.FromMinutes(10));
        await ShowAsync();

        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public async Task Stubborn_launcher_is_closed_every_time_but_told_about_once_a_minute()
    {
        await ShowAsync();
        for (var i = 1; i <= 50; i++)
        {
            _machine.Run(i, Machine.Editor, 1, Young);
            await ShowAsync();
        }

        Assert.Equal(50, _machine.Killed.Count);
        Assert.Single(_finished);
        Assert.Single(_machine.Log);

        _machine.Time.Advance(LaunchGuard.Quiet);
        _machine.Run(99, Machine.Editor, 1, Young);
        await ShowAsync();
        Assert.Equal(2, _finished.Count);
    }

    [Fact]
    public async Task Failure_is_told_once_and_is_not_repeated_every_second()
    {
        _machine.OnKill = _ => new TreeResult(ActionResult.AccessDenied, []);
        await ShowAsync();
        _machine.Run(1, Machine.Editor, 1, Young);
        await ShowAsync();
        await ShowAsync();

        Assert.Single(_machine.Killed);
        Assert.Equal(RuleStep.NotClosed, Assert.Single(_finished).Step);
    }

    [Fact]
    public async Task Launch_that_ended_by_itself_is_not_boasted_about()
    {
        _machine.OnKill = _ => new TreeResult(ActionResult.AlreadyExited, []);
        await ShowAsync();
        _machine.Run(1, Machine.Editor, 1, Young);
        await ShowAsync();

        Assert.Empty(_finished);
        Assert.Empty(_machine.Log);
    }

    [Theory]
    [InlineData(@"C:\Program Files\nodejs\node.exe")]
    [InlineData(@"C:\Windows\System32\Taskmgr.exe")]
    [InlineData(@"C:\Windows\regedit.exe")]
    public async Task Ban_written_by_hand_does_not_reach_windows_and_node(string path)
    {
        _machine.Rules = new RuleSet(false, []).With(Machine.Ban(path));
        await ShowAsync();
        _machine.Run(1, path, 1, Young);
        await ShowAsync();

        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public async Task Obstacle_is_named_before_the_ban()
    {
        var editor = ProgramIdentity.FromPath(Machine.Editor)!;
        Assert.Null(_guard.FindObstacle(editor));
        Assert.Equal(RefusalReason.PartOfWindows, _guard.FindObstacle(ProgramIdentity.FromPath(@"C:\WINDOWS\System32\Taskmgr.exe")!));
        Assert.Null(_guard.FindObstacle(ProgramIdentity.FromPath(@"C:\Windows2\a.exe")!));

        // Хватает одного процесса, который закрыть нельзя или нельзя без вопроса
        _machine.Run(1, Machine.Editor, 1, Old);
        var second = _machine.Run(2, Machine.Editor, 1, Old, parent: 1);
        await ShowAsync();
        Assert.Null(_guard.FindObstacle(editor));
        _machine.Verdicts[second] = ProtectionVerdict.Confirm(RefusalReason.Ancestor);
        Assert.Equal(RefusalReason.Ancestor, _guard.FindObstacle(editor));
    }

    [Fact]
    public async Task After_dispose_nothing_is_closed()
    {
        await ShowAsync();
        await _guard.DisposeAsync();
        _machine.Run(1, Machine.Editor, 1, Young);
        await ShowAsync();

        Assert.Empty(_machine.Killed);
    }

    private LaunchGuard CreateGuard()
    {
        var context = new ProtectionContext(4000, 1, @"C:\Windows", @"C:\Program Files", @"C:\ProgramData");
        var guard = new LaunchGuard(
            _machine, _machine, _machine, _machine, _machine, _machine, context, ban => $"запрет {ban.Program.Name}", _machine.Time);
        guard.Finished += record =>
        {
            lock (_finished)
                _finished.Add(record);
        };
        return guard;
    }

    /// <summary>Прошла секунда, пришёл кадр, и начатые закрытия кончились.</summary>
    private async Task ShowAsync()
    {
        _machine.Wait(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        await _guard.Closing;
    }
}
