using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

public sealed class RuleTrialTests : IDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);

    private readonly Machine _machine = new() { Pressure = PressureLevel.Low };
    private readonly RuleTrial _trial;

    public RuleTrialTests()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, minutes: 1)]);
        _trial = new RuleTrial(_machine, _machine, _machine, _machine, _machine, new CloseForecaster(_machine), _machine.Time);
        _machine.Focus(FocusSample.Nobody);
    }

    public void Dispose() => _trial.Dispose();

    [Fact]
    public void Trigger_is_written_with_everything_needed_to_judge_it()
    {
        var told = 0;
        _trial.Triggered += () => told++;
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
        var first = _trial.Programs;
        _machine.Time.Advance(TimeSpan.FromSeconds(1));
        _machine.Show();
        Assert.Same(first, _trial.Programs);

        _machine.Time.Advance(TimeSpan.FromSeconds(4));
        _machine.Show();
        Assert.NotSame(first, _trial.Programs);
    }

    [Fact]
    public void After_dispose_nothing_is_watched()
    {
        _trial.Dispose();
        _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Wait(TimeSpan.FromMinutes(5));

        Assert.Empty(_machine.Log);
    }

    private CloseForecast Fire()
    {
        _machine.Wait(TimeSpan.FromMinutes(1.5));
        return Assert.Single(_machine.Log).Close;
    }
}
