using Vahter.Core.Actions;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

/// <summary>Проба правила про фон: кого притормозил бы и когда вернул бы. Сама она никого не трогает.</summary>
public sealed class BackgroundWatcherTests : IDisposable
{
    private const string Chat = @"C:\Apps\Chat\chat.exe";
    private const string Node = @"C:\Program Files\nodejs\node.exe";
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);

    private readonly Machine _machine = new();
    private readonly BackgroundWatcher _watcher;
    private readonly ProcessKey _chat;
    private readonly ProcessKey _node;

    public BackgroundWatcherTests()
    {
        _watcher = new BackgroundWatcher(
            _machine, _machine, _machine, _machine, _machine, new SlowForecaster(_machine, _machine.PriorityOf, _machine, _machine),
            _machine.CreateKeeper(), _machine.Time);

        // Человек в чате, а чат запустил сборку
        _machine.Run(10, Machine.Editor, 1, Old);
        _chat = _machine.Run(1, Chat, 1, Old);
        _node = _machine.Run(2, Node, 2, TimeSpan.FromMinutes(1), parent: 1);
        _machine.Focus(FocusSample.Of(_chat));
        _machine.Show();
    }

    private IEnumerable<BackgroundNote> Notes => _machine.Log.Select(x => x.Background!);

    /// <summary>Разрешения менять приоритеты здесь нет ни в одном тесте, значит и просить об этом правило не должно.</summary>
    public void Dispose()
    {
        _watcher.Dispose();
        Assert.Empty(_machine.PriorityCalls);
        Assert.All(Notes, note => Assert.Equal(SlowResult.Recorded, note.Result));
    }

    [Fact]
    public void Heavy_work_of_the_active_program_is_background_and_the_record_says_everything()
    {
        var told = 0;
        _watcher.Recorded += _ => told++;
        _machine.Load(_node, 60);
        _machine.HiddenLoad = 35;
        Wait(5);
        Assert.Empty(_machine.Log);
        Wait(60);

        var record = Assert.Single(_machine.Log);
        Assert.Equal(1, told);
        Assert.Equal(new RuleTrigger
        {
            AtUtc = record.AtUtc,
            ProgramName = "node.exe",
            ProgramPath = Node,
            HeldFor = BackgroundRule.BusyFor,
            PrivateBytes = Machine.Gigabytes(2),
            WorkingSetBytes = Machine.Gigabytes(1),
            Background = new BackgroundNote { CpuPercent = 60, TotalCpuPercent = 95, StartedBy = "chat.exe", Slow = SlowForecast.WouldSlow },
        }, record);
        Assert.Equal(TimeSpan.FromSeconds(55), _machine.Time.Now - record.AtUtc);
    }

    [Fact]
    public void It_would_return_everything_when_the_processor_calms_down()
    {
        _machine.Load(_node, 90);
        Wait(60);
        _machine.Load(_node, 70);
        Wait(60);
        Assert.Single(_machine.Log);

        _machine.Load(_node, 10);
        Wait(25);
        Assert.Single(_machine.Log);
        Wait(5);

        Assert.Equal((SlowEnd.CalmedDown, TimeSpan.FromSeconds(140)), (_machine.Log[1].Background!.End, _machine.Log[1].Background!.Lasted));
        Assert.Equal("node.exe", _machine.Log[1].ProgramName);

        // Забит снова: это уже новый случай
        _machine.Load(_node, 90);
        Wait(20);
        Assert.Equal(3, _machine.Log.Count);
    }

    [Theory]
    [InlineData(80, 600)]
    [InlineData(100, 5)]
    public void Load_that_is_low_or_short_is_not_a_reason(double percent, int seconds)
    {
        _machine.Load(_node, percent);
        Wait(seconds);
        _machine.Load(_node, 0);
        Wait(60);

        Assert.Empty(_machine.Log);
    }

    [Fact]
    public void One_quiet_second_does_not_start_the_count_again()
    {
        for (var i = 0; i < 4; i++)
        {
            _machine.Load(_node, 100);
            _machine.Wait(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1));
            _machine.Load(_node, 40);
            _machine.Wait(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        // В среднем за шаг 88%
        Assert.Equal(88, Assert.Single(Notes).TotalCpuPercent);
    }

    [Fact]
    public void Light_work_is_left_alone_and_small_processes_of_one_file_are_counted_together()
    {
        _machine.HiddenLoad = 60;
        _machine.Load(_node, 4);
        for (var pid = 100; pid < 110; pid++)
            _machine.Load(_machine.Run(pid, @"C:\VS\cl.exe", 0.1, TimeSpan.FromMinutes(1), parent: 2), 3);
        Wait(60);

        Assert.Equal(("cl.exe", 30), (Assert.Single(_machine.Log).ProgramName, Notes.Single().CpuPercent));
    }

    [Theory]
    [InlineData(Chat)]
    [InlineData(@"C:\Apps\Chat\bin\helper.exe")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\EdgeWebView\msedgewebview2.exe")]
    public void Window_the_human_works_in_is_never_slowed(string path)
    {
        _machine.Load(_machine.Run(3, path, 0.1, Old, parent: 1), 95);
        Wait(120);

        Assert.Equal(SlowForecast.InUse, Assert.Single(Notes).Slow);
    }

    [Fact]
    public void Same_file_in_another_program_is_another_work()
    {
        // Второй node запустил редактор. В нём никто не работает, но и первый притормозили бы сам по себе
        var second = _machine.Run(3, Node, 0.1, Old, parent: 10);
        _machine.Load(_node, 45);
        _machine.Load(second, 45);
        Wait(60);

        Assert.Equal(["chat.exe", "editor.exe"], Notes.Select(x => x.StartedBy).Order());
        Assert.All(Notes, x => Assert.Equal((SlowForecast.WouldSlow, 45), (x.Slow, x.CpuPercent)));
    }

    [Fact]
    public void Program_the_human_left_is_background_until_he_opens_it()
    {
        _machine.Load(_chat, 95);
        Wait(60);
        Assert.Equal(SlowForecast.InUse, Assert.Single(Notes).Slow);

        _machine.Focus(FocusSample.Nobody);
        Wait(20);
        _machine.Focus(FocusSample.Of(_chat));
        Wait(30);
        Assert.Equal([SlowForecast.InUse, SlowForecast.WouldSlow, SlowForecast.WouldSlow], Notes.Select(x => x.Slow));
        Assert.Equal([null, null, SlowEnd.Opened], Notes.Select(x => x.End));
        Assert.Null(_machine.Log[1].Background!.StartedBy);

        // Ушёл снова: сначала опять надо продержаться
        _machine.Focus(FocusSample.Nobody);
        Wait(60);
        Assert.Equal(4, _machine.Log.Count);
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void Rule_does_not_answer_for_the_human(VerdictKind kind)
    {
        _machine.Verdicts[_node] = new ProtectionVerdict(kind, RefusalReason.Explorer);
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Equal(SlowForecast.Protected, Assert.Single(Notes).Slow);
        Assert.All(_machine.Asked, action => Assert.Equal(ProcessAction.SetPriority, action));
    }

    [Theory]
    [InlineData(ProcessPriority.Idle)]
    [InlineData(ProcessPriority.BelowNormal)]
    [InlineData(ProcessPriority.High)]
    [InlineData(null)]
    public void Priority_somebody_has_already_chosen_is_kept(ProcessPriority? priority)
    {
        // Рядом есть и обычный процесс того же файла, но работает не он
        _machine.Run(3, Node, 0.1, Old, parent: 1);
        _machine.Priorities[_node] = priority;
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Equal(SlowForecast.OwnPriority, Assert.Single(Notes).Slow);
    }

    [Fact]
    public void Refusal_that_can_pass_is_told_once_and_then_asked_again()
    {
        _machine.Load(_node, 95);
        _machine.Focus(FocusSample.Unknown);
        Wait(60);
        _machine.IsScreenOn = false;
        Wait(60);
        (_machine.IsScreenOn, _machine.Sounding) = (true, null);
        _machine.Focus(FocusSample.Nobody);
        Wait(60);
        _machine.Sounding = [2];
        Wait(60);
        _machine.Sounding = [1];
        Wait(60);

        Assert.Equal(
            [SlowForecast.FocusUnknown, SlowForecast.NobodyAtScreen, SlowForecast.SoundUnknown, SlowForecast.Sound, SlowForecast.WouldSlow],
            Notes.Select(x => x.Slow));
    }

    [Fact]
    public void Sound_screen_and_exit_end_it_too()
    {
        _machine.Load(_node, 95);
        Wait(20);
        _machine.Sounding = [2];
        Wait(5);
        Assert.Equal(SlowEnd.Sound, Notes.Last().End);

        _machine.Sounding = [];
        Wait(20);
        _machine.IsScreenOn = false;
        Wait(5);
        Assert.Equal(SlowEnd.NobodyAtScreen, Notes.Last().End);

        _machine.IsScreenOn = true;
        Wait(20);
        _machine.Close(_node);
        _machine.HiddenLoad = 95;
        Wait(5);
        Assert.Equal(SlowEnd.Exited, Notes.Last().End);
        Wait(600);
        Assert.Equal(SlowEnd.Exited, Notes.Last().End);
    }

    [Fact]
    public void Sleep_is_not_counted()
    {
        _machine.Load(_node, 95);
        Wait(30);
        _machine.Time.Advance(TimeSpan.FromHours(3));
        _machine.Show();

        Assert.Equal((SlowEnd.Slept, TimeSpan.FromSeconds(20)), (Notes.Last().End, Notes.Last().Lasted));
        Wait(5);
        Assert.Equal(2, _machine.Log.Count);
        Wait(10);
        Assert.Equal(3, _machine.Log.Count);
    }

    [Fact]
    public void Switched_off_rule_forgets_everything()
    {
        _machine.Load(_node, 95);
        Wait(30);
        Assert.Single(_machine.Log);

        _machine.Rules = RuleSet.Default with { IsBackgroundOn = false };
        Wait(600);
        Assert.Single(_machine.Log);

        _machine.Rules = RuleSet.Default;
        _machine.Show();
        Wait(5);
        Assert.Single(_machine.Log);
        Wait(10);
        Assert.Equal([null, null], Notes.Select(x => x.End));
    }

    [Fact]
    public void After_dispose_nothing_is_watched()
    {
        _watcher.Dispose();
        _machine.Load(_node, 95);
        Wait(120);

        Assert.Empty(_machine.Log);
        Assert.Empty(_machine.Killed);
    }

    private void Wait(int seconds) => _machine.Wait(TimeSpan.FromSeconds(seconds));
}
