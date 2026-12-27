using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;

namespace Vahter.Core.Tests.Rules;

public sealed class EcoKeeperTests : IAsyncDisposable
{
    private const string Node = @"C:\Program Files\nodejs\node.exe";

    private static readonly TimeSpan Old = TimeSpan.FromHours(5);
    private static readonly TimeSpan Young = TimeSpan.Zero;

    private readonly Machine _machine = new();
    private EcoKeeper _keeper;

    public EcoKeeperTests() => _keeper = CreateKeeper();

    public ValueTask DisposeAsync()
    {
        _keeper.Dispose();
        return _machine.DisposeAsync();
    }

    [Fact]
    public void Nobody_is_touched_until_asked()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Wait(TimeSpan.FromMinutes(1));

        Assert.Empty(_machine.SpeedCalls);
        Assert.False(IsOn(1));
    }

    [Fact]
    public void Whole_program_is_slowed_with_everything_it_starts_later()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Run(2, @"C:\Apps\Editor\helper.exe", 1, Old - TimeSpan.FromHours(1), parent: 1);
        _machine.Run(9, @"D:\other.exe", 1, Old);
        _machine.Show();

        var change = Turn(1, isOn: true);
        Assert.Equal((ActionResult.Done, 0, false), (change!.Root, change.Left, change.Program!.IsOneRun));
        Assert.Equal([(1, SpeedMode.Eco, ActionInitiator.User), (2, SpeedMode.Eco, ActionInitiator.User)], _machine.SpeedCalls.Order());
        Assert.True(IsOn(1));
        Assert.False(IsOn(9));

        // Новый ребёнок и его ребёнок. Это уже не человек, и в журнале так и сказано. Прежних второй раз не трогают
        _machine.SpeedCalls.Clear();
        _machine.Run(3, Node, 1, Young, parent: 2);
        _machine.Show();
        _machine.Run(4, @"C:\tool.exe", 1, Young, parent: 3);
        _machine.Show();
        _machine.Show();
        var rule = ActionInitiator.Rule("режим editor.exe");
        Assert.Equal([(3, SpeedMode.Eco, rule), (4, SpeedMode.Eco, rule)], _machine.SpeedCalls);
    }

    [Fact]
    public void Child_that_outlived_its_parent_still_belongs_to_the_program()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        var middle = _machine.Run(2, @"C:\start.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.Run(3, @"C:\tool.exe", 1, TimeSpan.FromMinutes(1), parent: 2);
        _machine.Show();
        Turn(1, isOn: true);

        // В кадре tool.exe теперь отдельная программа, но её детей замедляют, а сняв флажок, возвращают всех
        _machine.Close(middle);
        _machine.Run(4, @"C:\late.exe", 1, Young, parent: 3);
        _machine.Show();
        Assert.Equal(SpeedMode.Eco, _machine.Speeds[Key(4)]);

        Turn(1, isOn: false);
        Assert.Equal((SpeedMode.Auto, SpeedMode.Auto, SpeedMode.Auto), (_machine.Speeds[Key(1)], _machine.Speeds[Key(3)], _machine.Speeds[Key(4)]));
    }

    [Fact]
    public void Explorer_started_from_the_program_is_not_its_part()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Run(2, @"C:\Windows\explorer.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.Run(3, @"C:\game.exe", 1, TimeSpan.FromMinutes(1), parent: 2);
        _machine.Show();
        Turn(1, isOn: true);

        Assert.Equal([1], _machine.SpeedCalls.Select(x => x.Pid));
    }

    [Fact]
    public void Switching_off_returns_what_each_process_had()
    {
        var full = _machine.Run(1, Machine.Editor, 1, Old);
        var auto = _machine.Run(2, @"C:\a.exe", 1, TimeSpan.FromHours(1), parent: 1);
        var own = _machine.Run(3, @"C:\b.exe", 1, TimeSpan.FromHours(1), parent: 1);
        var changed = _machine.Run(4, @"C:\c.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.Speeds[full] = SpeedMode.Full;
        _machine.Speeds[own] = SpeedMode.Eco;
        _machine.Show();
        Turn(1, isOn: true);

        // Этот передумал сам, и спорить с ним не надо: ни сейчас, ни потом
        _machine.Speeds[changed] = SpeedMode.Full;
        _machine.SpeedCalls.Clear();
        _machine.Show();
        Assert.Empty(_machine.SpeedCalls);

        Turn(1, isOn: false);
        Assert.Equal([(1, SpeedMode.Full), (2, SpeedMode.Auto)], _machine.SpeedCalls.Select(x => (x.Pid, x.Mode)).Order());
        Assert.Equal(SpeedMode.Eco, _machine.Speeds[own]);
        Assert.Equal(SpeedMode.Auto, _machine.Speeds[auto]);
        Assert.False(IsOn(1));

        _machine.SpeedCalls.Clear();
        _machine.Run(5, @"C:\d.exe", 1, Young, parent: 1);
        _machine.Show();
        Assert.Empty(_machine.SpeedCalls);
    }

    [Fact]
    public void Choice_survives_a_restart_of_the_program_an_update_and_vahter_itself()
    {
        var old = _machine.Run(1, @"C:\Apps\Chat\1.0.5\chat.exe", 1, Old);
        _machine.Show();
        Turn(1, isOn: true);
        _machine.Close(old);
        _machine.Show();
        _machine.Run(2, @"C:\Apps\Chat\1.0.6\chat.exe", 1, Young);
        _machine.Show();
        Assert.Equal(SpeedMode.Eco, _machine.Speeds[Key(2)]);

        // Новый Vahter застаёт процесс уже медленным. Чей это выбор, неизвестно, но снятый флажок обязан ускорить
        _keeper.Dispose();
        _keeper = CreateKeeper();
        _machine.Show();
        Assert.True(IsOn(2));
        Turn(2, isOn: false);
        Assert.Equal(SpeedMode.Auto, _machine.Speeds[Key(2)]);
    }

    [Fact]
    public void For_node_it_is_one_run_only()
    {
        var first = _machine.Run(1, Node, 1, Old);
        _machine.Run(2, Node, 1, Old);
        _machine.Run(3, @"C:\tool.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.Show();

        Assert.True(Turn(1, isOn: true)!.Program!.IsOneRun);
        Assert.Equal((true, false), (IsOn(1), IsOn(2)));
        Assert.False(_machine.Speeds.ContainsKey(Key(2)));

        // Запуск кончился: выбор забыт, а оставшийся от него процесс возвращён
        _machine.Close(first);
        _machine.Show();
        Assert.Empty(_machine.Rules.EcoPrograms);
        Assert.Equal(SpeedMode.Auto, _machine.Speeds[Key(3)]);
    }

    [Fact]
    public void Refused_program_is_not_marked_and_its_children_are_put_back()
    {
        var root = _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Run(2, @"C:\a.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.SpeedAnswers[root] = ActionResult.Refused(RefusalReason.Critical);
        _machine.Show();

        var change = Turn(1, isOn: true);

        Assert.Equal(RefusalReason.Critical, change!.Root.Reason);
        Assert.False(IsOn(1));
        Assert.Equal(SpeedMode.Auto, _machine.Speeds[Key(2)]);
    }

    [Fact]
    public void Child_that_did_not_yield_is_counted_and_not_tried_every_second()
    {
        _machine.Run(1, Machine.Editor, 1, Old);
        var admin = _machine.Run(2, @"C:\a.exe", 1, TimeSpan.FromHours(1), parent: 1);
        _machine.SpeedAnswers[admin] = ActionResult.AccessDenied;
        _machine.Show();

        Assert.Equal((ActionResult.Done, 1), (Turn(1, isOn: true)!.Root, _machine.SpeedCalls.Count(x => x.Pid == 2)));
        _machine.Wait(TimeSpan.FromMinutes(1));
        Assert.Equal(1, _machine.SpeedCalls.Count(x => x.Pid == 2));

        // Режима он не получал, и возвращать ему нечего
        Turn(1, isOn: false);
        Assert.Equal(1, _machine.SpeedCalls.Count(x => x.Pid == 2));
    }

    [Fact]
    public void Nothing_changes_when_the_choice_is_not_saved_or_the_program_is_gone()
    {
        var key = _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Show();
        var id = _machine.LastFrame!.Programs[0].Id;
        _machine.IsDiskFull = true;
        Assert.Null(_keeper.Turn(id, isOn: true));
        Assert.Empty(_machine.SpeedCalls);

        _machine.IsDiskFull = false;
        _machine.Close(key);
        _machine.Show();
        Assert.Null(_keeper.Turn(id, isOn: true)!.Program);
        Assert.Empty(_machine.Rules.EcoPrograms);
    }

    private EcoKeeper CreateKeeper() =>
        new(_machine, _machine, _machine, _machine, _machine.SpeedOf, program => $"режим {program.Name}");

    private ProcessKey Key(int pid) => _machine.LastFrame!.Tree.All.Single(node => node.Key.Pid == pid).Key;

    private EcoChange? Turn(int pid, bool isOn) =>
        _keeper.Turn(_machine.LastFrame!.Programs.Single(program => program.Roots.Any(root => root.Pid == pid)).Id, isOn);

    private bool IsOn(int pid)
    {
        var program = _machine.LastFrame!.Programs.Single(x => x.Roots.Any(root => root.Pid == pid));
        return _keeper.IsOn(program, _machine.PathOf(program.Roots[0]));
    }
}
