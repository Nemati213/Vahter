using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

public sealed class RuleWatcherTests : IAsyncDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);

    private readonly Machine _machine = new() { Pressure = PressureLevel.Low };
    private readonly RuleCloser _closer;
    private readonly RuleWatcher _watcher;

    public RuleWatcherTests()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, minutes: 1)]);
        var forecaster = new CloseForecaster(_machine, _machine);
        _closer = new RuleCloser(_machine, forecaster, _machine, _ => "правило", _machine.Time);
        _watcher = new RuleWatcher(_machine, _machine, _machine, _machine, _machine, forecaster, _closer, _machine.Time);
        _machine.Focus(FocusSample.Nobody);
    }

    public ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        return _closer.DisposeAsync();
    }

    [Fact]
    public void Trigger_is_written_with_everything_needed_to_judge_it()
    {
        var told = 0;
        _watcher.Triggered += _ => told++;
        _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Wait(TimeSpan.FromMinutes(5));

        var trigger = Assert.Single(_machine.Log);
        Assert.Equal(1, told);
        Assert.Equal(new RuleTrigger
        {
            AtUtc = trigger.AtUtc,
            ProgramName = "editor.exe",
            ProgramPath = Machine.Editor,
            LimitBytes = Machine.Gigabytes(2),
            HeldFor = TimeSpan.FromMinutes(1),
            PrivateBytes = Machine.Gigabytes(3),
            WorkingSetBytes = Machine.Gigabytes(1.5),
            Close = CloseForecast.WouldClose,
        }, trigger);
        Assert.InRange(_machine.Time.Now - trigger.AtUtc, TimeSpan.FromMinutes(3.8), TimeSpan.FromMinutes(4.1));
    }

    [Fact]
    public void Growth_is_written_without_a_limit()
    {
        _machine.Rules = RuleSet.Default;
        var key = _machine.Run(1, Machine.Editor, 1, Old);
        _machine.Wait(TimeSpan.FromMinutes(1));
        _machine.Resize(key, 4);
        _machine.Wait(TimeSpan.FromMinutes(6));

        var trigger = Assert.Single(_machine.Log);
        Assert.Null(trigger.LimitBytes);
        Assert.Equal(Machine.Gigabytes(3), trigger.GrowthBytes);
        Assert.Equal(GrowthRule.HoldFor, trigger.HeldFor);
    }

    [Fact]
    public void Enough_memory_means_there_is_nothing_to_close_for()
    {
        _machine.Pressure = PressureLevel.Normal;
        _machine.Run(1, Machine.Editor, 3, Old);

        Assert.Equal(CloseForecast.EnoughMemory, Fire());
    }

    [Theory]
    [InlineData(1, CloseForecast.InUse)]
    [InlineData(2, CloseForecast.InUse)]
    [InlineData(3, CloseForecast.WouldClose)]
    [InlineData(4, CloseForecast.WouldClose)]
    public void Program_in_use_is_known_by_any_of_its_windows(int focusedPid, CloseForecast expected)
    {
        ProcessKey[] keys =
        [
            _machine.Run(1, Machine.Editor, 3, Old),
            _machine.Run(2, @"C:\Apps\Editor\window.exe", 0.1, TimeSpan.FromHours(1), parent: 1),
            _machine.Run(3, @"C:\Apps\Other\other.exe", 0.1, Old),
            new(4, 1),
        ];
        _machine.Focus(FocusSample.Of(keys[focusedPid - 1]));

        Assert.Equal(expected, Fire());
    }

    [Fact]
    public void Warning_nobody_would_see_is_not_a_warning()
    {
        _machine.IsWatched = false;
        _machine.Run(1, Machine.Editor, 3, Old);

        Assert.Equal(CloseForecast.NobodyWatching, Fire());
    }

    [Fact]
    public void Unknown_focus_is_not_taken_for_an_empty_one()
    {
        _machine.Focus(FocusSample.Unknown);
        _machine.Run(1, Machine.Editor, 3, Old);

        Assert.Equal(CloseForecast.FocusUnknown, Fire());
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void Rule_does_not_answer_for_the_human(VerdictKind kind)
    {
        // Хватает одного из корней: закрыть половину программы это не закрыть её
        _machine.Run(1, Machine.Editor, 1.5, Old);
        var second = _machine.Run(2, Machine.Editor, 1.5, TimeSpan.FromHours(1));
        _machine.Verdicts[second] = new ProtectionVerdict(kind, RefusalReason.Explorer);

        // Даже если памяти хватает: причина, которая не пройдёт, важнее
        _machine.Pressure = PressureLevel.Normal;
        Assert.Equal(CloseForecast.Protected, Fire());
        Assert.All(_machine.Asked, action => Assert.Equal(ProcessAction.KillTree, action));
    }

    [Fact]
    public void Nobody_knows_what_is_inside_node()
    {
        _machine.Rules = RuleSet.Default;
        var key = _machine.Run(1, @"C:\Program Files\nodejs\node.exe", 1, Old);
        _machine.Wait(TimeSpan.FromMinutes(1));
        _machine.Resize(key, 4);
        _machine.Wait(TimeSpan.FromMinutes(6));

        Assert.Equal(CloseForecast.ManyInside, Assert.Single(_machine.Log).Close);
    }

    [Fact]
    public void Frames_that_come_every_second_are_not_all_checked()
    {
        _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Show();
        var first = _watcher.Programs;
        _machine.Time.Advance(TimeSpan.FromSeconds(1));
        _machine.Show();
        Assert.Same(first, _watcher.Programs);

        _machine.Time.Advance(TimeSpan.FromSeconds(4));
        _machine.Show();
        Assert.NotSame(first, _watcher.Programs);
    }

    [Fact]
    public void After_dispose_nothing_is_watched()
    {
        _watcher.Dispose();
        _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Wait(TimeSpan.FromMinutes(5));

        Assert.Empty(_machine.Log);
    }

    [Theory]
    [InlineData(RuleReaction.Record)]
    [InlineData(RuleReaction.Warn)]
    public void Only_permission_to_close_closes(RuleReaction reaction)
    {
        // Всё остальное за закрытие: памяти нет, человек занят другим, политика не против
        _machine.Rules = new RuleSet(true, [Machine.Limit(Machine.Editor, 2, 1, reaction: reaction)], reaction);
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Wait(TimeSpan.FromMinutes(5));
        _machine.Resize(key, 6);
        _machine.Wait(TimeSpan.FromMinutes(30));

        Assert.Equal([reaction, reaction], _machine.Log.Select(x => x.Reaction));
        Assert.All(_machine.Log, x => Assert.Equal((RuleStep.Triggered, CloseForecast.WouldClose), (x.Step, x.Close)));
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public void Cpu_trigger_is_written_with_the_load_and_says_nothing_about_closing()
    {
        var told = new List<RuleTrigger>();
        _watcher.Triggered += told.Add;
        _machine.Rules = new RuleSet(false, []).With(Machine.Cpu(Machine.Editor, 30, 5, reaction: RuleReaction.Warn));
        _machine.Load(_machine.Run(1, Machine.Editor, 3, Old), 41.26);
        _machine.Wait(TimeSpan.FromMinutes(20));

        var trigger = Assert.Single(_machine.Log);
        Assert.Equal([trigger], told);
        Assert.Equal(new RuleTrigger
        {
            AtUtc = trigger.AtUtc,
            ProgramName = "editor.exe",
            ProgramPath = Machine.Editor,
            HeldFor = TimeSpan.FromMinutes(5),
            PrivateBytes = Machine.Gigabytes(3),
            WorkingSetBytes = Machine.Gigabytes(1.5),
            Reaction = RuleReaction.Warn,
            Cpu = new CpuNote { LimitPercent = 30, AveragePercent = 41.3 },
        }, trigger);
        Assert.Empty(_machine.Asked);
    }

    [Fact]
    public void Cpu_rule_sees_every_frame()
    {
        // Работает каждую пятую секунду. По одному кадру из пяти вышло бы либо 100 процентов, либо ноль
        _machine.Rules = new RuleSet(false, []).With(Machine.Cpu(Machine.Editor, 15, 1));
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        for (var second = 0; second < 120; second++)
        {
            _machine.Load(key, second % 5 == 2 ? 100 : 0);
            _machine.Wait(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        Assert.Equal(20, Assert.Single(_machine.Log).Cpu!.AveragePercent, 0);
    }

    [Fact]
    public void Cpu_rule_never_closes_even_when_told_to()
    {
        // Всё за закрытие: памяти нет, человек занят другим, политика не против. Но это правило не про память
        _machine.Rules = new RuleSet(false, []).With(Machine.Cpu(Machine.Editor, 30, 1, reaction: RuleReaction.Close));
        _machine.Load(_machine.Run(1, Machine.Editor, 3, Old), 90);
        _machine.Wait(TimeSpan.FromMinutes(30));

        Assert.Single(_machine.Log);
        Assert.Empty(_machine.Killed);
    }

    private CloseForecast? Fire()
    {
        _machine.Wait(TimeSpan.FromMinutes(1.5));
        return Assert.Single(_machine.Log).Close;
    }
}
