using Vahter.Core.Actions;
using Vahter.Core.Memory;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Rules;

/// <summary>Самое опасное место этапа: здесь программы закрываются без человека.</summary>
public sealed class RuleCloserTests : IAsyncDisposable
{
    private const string Other = @"C:\Apps\Other\other.exe";
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private readonly Machine _machine = new() { Pressure = PressureLevel.Low };
    private readonly RuleCloser _closer;
    private readonly RuleWatcher _watcher;
    private readonly List<CloseWarning?> _warnings = [];
    private readonly List<RuleTrigger> _finished = [];

    public RuleCloserTests()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, 1, reaction: RuleReaction.Close)]);
        var forecaster = new CloseForecaster(_machine, _machine);
        _closer = new RuleCloser(_machine, forecaster, _machine, limit => limit?.Program.Name ?? "рост", _machine.Time);
        _watcher = new RuleWatcher(_machine, _machine, _machine, _machine, _machine, forecaster, _closer, _machine.Time);
        _closer.WarningChanged += _warnings.Add;
        _closer.Finished += x =>
        {
            lock (_finished)
                _finished.Add(x);
        };
        _machine.Focus(FocusSample.Nobody);
    }

    private bool IsWarned => _warnings.Count > 0 && _warnings[^1] is not null;

    public ValueTask DisposeAsync()
    {
        _watcher.Dispose();
        return _closer.DisposeAsync();
    }

    [Fact]
    public void Program_is_closed_a_minute_after_the_warning_in_the_name_of_the_rule()
    {
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        var warning = _warnings[^1]!;
        Assert.Equal(("editor.exe", Machine.Editor, Machine.Gigabytes(3)), (warning.ProgramName, warning.ProgramPath, warning.PrivateBytes));

        Wait(55);
        Assert.Empty(_machine.Killed);
        Wait(5);
        WaitForEnd();

        Assert.Equal((key, ActionInitiator.Rule("editor.exe"), false), Assert.Single(_machine.Killed));
        Assert.Equal([RuleStep.Triggered, RuleStep.Closed], _machine.Log.Select(x => x.Step));
        Assert.All(_machine.Log, x => Assert.Equal(RuleReaction.Close, x.Reaction));
        Assert.False(IsWarned);
    }

    [Fact]
    public void It_waits_for_a_shortage_and_every_warning_lasts_a_full_minute()
    {
        _machine.Pressure = PressureLevel.Normal;
        _machine.Run(1, Machine.Editor, 3, Old);
        Wait(600);
        Assert.Empty(_warnings);
        Assert.Equal(CloseForecast.EnoughMemory, Assert.Single(_machine.Log).Close);

        _machine.Pressure = PressureLevel.Low;
        Wait(50);
        Assert.True(IsWarned);
        _machine.Pressure = PressureLevel.Normal;
        Wait(5);
        Assert.False(IsWarned);

        _machine.Pressure = PressureLevel.Critical;
        Wait(60);
        Assert.True(IsWarned);
        Assert.Empty(_machine.Killed);
        Wait(5);
        WaitForEnd();
        Assert.Single(_machine.Killed);
    }

    [Fact]
    public void Program_the_human_returned_to_is_left_alone_until_he_leaves()
    {
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        Wait(50);
        _machine.Focus(FocusSample.Of(key));
        Wait(5);
        Assert.False(IsWarned);
        Wait(600);
        Assert.Empty(_machine.Killed);

        _machine.Focus(FocusSample.Nobody);
        Wait(60);
        Assert.True(IsWarned);
        Assert.Empty(_machine.Killed);
        Wait(5);
        WaitForEnd();
        Assert.Single(_machine.Killed);
    }

    [Fact]
    public void Nothing_is_closed_while_nobody_could_say_no()
    {
        _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        Wait(50);

        // Человек заблокировал ноутбук и ушёл обедать
        _machine.IsWatched = false;
        Wait(3600);
        Assert.False(IsWarned);
        Assert.Empty(_machine.Killed);

        _machine.IsWatched = true;
        Wait(60);
        Assert.True(IsWarned);
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public void Sleep_does_not_count_as_a_warning()
    {
        _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        Wait(30);
        _machine.Time.Advance(TimeSpan.FromHours(8));
        Wait(60);
        Assert.Empty(_machine.Killed);
        Assert.True(IsWarned);

        Wait(5);
        WaitForEnd();
        Assert.Single(_machine.Killed);
    }

    [Fact]
    public void No_means_no_until_the_rule_fires_again()
    {
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        Wait(55);
        Assert.True(_closer.TryCancel(_warnings[^1]!.Key));
        Assert.False(IsWarned);
        Wait(3600);
        Assert.Empty(_machine.Killed);
        Assert.Equal([RuleStep.Triggered, RuleStep.Cancelled], _machine.Log.Select(x => x.Step));

        // Уменьшилась и выросла снова: это уже новое срабатывание
        _machine.Resize(key, 1);
        Wait(5);
        _machine.Resize(key, 3);
        Wait(65);
        Assert.True(IsWarned);
    }

    [Fact]
    public void No_is_heard_even_if_the_warning_had_just_gone()
    {
        _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        var key = _warnings[^1]!.Key;
        _machine.Pressure = PressureLevel.Normal;
        Wait(5);
        Assert.False(IsWarned);

        Assert.True(_closer.TryCancel(key));
        _machine.Pressure = PressureLevel.Low;
        Wait(600);
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public void Late_no_is_answered_honestly()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _machine.OnKill = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return new TreeResult(ActionResult.Done, []);
        };
        _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        var key = _warnings[^1]!.Key;
        Wait(60);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        Assert.False(_closer.TryCancel(key));

        // Пока закрывается одна, кадры идут, но вторую никто не начинает
        Wait(120);
        Assert.Single(_machine.Killed);
        release.Set();
        WaitForEnd();
        Assert.Equal(RuleStep.Closed, _finished[^1].Step);
    }

    [Fact]
    public void Changed_mind_stops_the_countdown()
    {
        RuleSet[] changes =
        [
            new(false, []),
            new(false, [Machine.Limit(Machine.Editor, 2, 1, isOn: false, RuleReaction.Close)]),
            new(false, [Machine.Limit(Machine.Editor, 2, 1)]),
            new(false, [Machine.Limit(Machine.Editor, 2, 1, reaction: RuleReaction.Warn)]),
        ];
        var rules = _machine.Rules;
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        foreach (var change in changes)
        {
            WaitForWarning();
            _machine.Rules = change;
            Wait(5);
            Assert.False(IsWarned);
            Wait(300);

            _machine.Rules = rules;
        }

        Assert.Empty(_machine.Killed);
        Assert.Contains(_machine.Programs(), x => x.Roots.Contains(key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Program_that_shrank_or_left_by_itself_is_forgotten(bool isClosed)
    {
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        if (isClosed)
            _machine.Close(key);
        else
            _machine.Resize(key, 1.9);
        Wait(5);
        Assert.False(IsWarned);
        Wait(300);

        Assert.Empty(_machine.Killed);
        Assert.Empty(_finished);
    }

    [Fact]
    public void One_at_a_time_and_the_second_survives_if_the_first_was_enough()
    {
        _machine.Rules = _machine.Rules.With(Machine.Limit(Other, 2, 1, reaction: RuleReaction.Close));
        _machine.Run(1, Machine.Editor, 3, Old);
        var bigger = _machine.Run(2, Other, 5, Old);
        _machine.OnKill = root =>
        {
            _machine.Close(root);
            _machine.Pressure = PressureLevel.Normal;
            return new TreeResult(ActionResult.Done, []);
        };
        WaitForWarning();
        Assert.Equal("other.exe", _warnings[^1]!.ProgramName);
        Wait(60);
        WaitForEnd();
        Wait(600);

        Assert.Equal(bigger, Assert.Single(_machine.Killed).Root);
        Assert.False(IsWarned);
    }

    [Fact]
    public void Growth_is_a_reason_for_an_hour_and_not_longer()
    {
        _machine.Rules = new RuleSet(true, [], RuleReaction.Close);
        _machine.Pressure = PressureLevel.Normal;
        var key = _machine.Run(1, Machine.Editor, 1, Old);
        Wait(60);
        _machine.Resize(key, 4);
        Wait(360);
        Assert.Single(_machine.Log);

        // Памяти стало мало уже через час с лишним
        Wait(3600);
        _machine.Pressure = PressureLevel.Low;
        Wait(600);
        Assert.Empty(_warnings);

        // А вот так сразу
        _machine.Resize(key, 7);
        Wait(360);
        Assert.True(IsWarned);
        Wait(65);
        WaitForEnd();
        Assert.Equal(ActionInitiator.Rule("рост"), Assert.Single(_machine.Killed).By);
    }

    [Theory]
    [InlineData(VerdictKind.Refused)]
    [InlineData(VerdictKind.NeedsConfirmation)]
    public void Rule_never_closes_what_the_policy_does_not_simply_allow(VerdictKind kind)
    {
        var key = _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Verdicts[key] = new ProtectionVerdict(kind, RefusalReason.Shell);
        Wait(1800);

        Assert.Equal(CloseForecast.Protected, Assert.Single(_machine.Log).Close);
        Assert.Empty(_warnings);
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public void Node_is_never_closed()
    {
        _machine.Rules = new RuleSet(true, [], RuleReaction.Close);
        var key = _machine.Run(1, @"C:\Program Files\nodejs\node.exe", 1, Old);
        Wait(60);
        _machine.Resize(key, 6);
        Wait(1800);

        Assert.Equal(CloseForecast.ManyInside, Assert.Single(_machine.Log).Close);
        Assert.Empty(_warnings);
        Assert.Empty(_machine.Killed);
    }

    [Fact]
    public void Every_root_is_closed_and_the_sum_is_honest()
    {
        var refused = ActionResult.Refused(RefusalReason.Shell);
        var first = _machine.Run(1, Machine.Editor, 2, Old);
        var second = _machine.Run(2, Machine.Editor, 2, TimeSpan.FromHours(1));
        (TreeResult First, TreeResult Second, RuleStep Expected)[] cases =
        [
            (new(ActionResult.Done, []), new(ActionResult.AlreadyExited, []), RuleStep.Closed),
            (new(ActionResult.Done, []), new(ActionResult.AccessDenied, []), RuleStep.PartlyClosed),
            (new(ActionResult.Done, [new(second, "x", refused)]), new(ActionResult.Done, []), RuleStep.PartlyClosed),
            (new(refused, []), new(ActionResult.AccessDenied, []), RuleStep.NotClosed),
        ];
        foreach (var (firstResult, secondResult, expected) in cases)
        {
            _machine.Killed.Clear();
            _finished.Clear();
            _machine.OnKill = root => root == first ? firstResult : secondResult;
            WaitForWarning();
            Wait(60);
            WaitForEnd();

            Assert.Equal([first, second], _machine.Killed.Select(x => x.Root));
            Assert.Equal(expected, Assert.Single(_finished).Step);

            // Не закрылась: второй попытки подряд не будет, пока правило не сработает снова
            Wait(600);
            Assert.Equal(2, _machine.Killed.Count);
            _machine.Resize(first, 0.1);
            _machine.Resize(second, 0.1);
            Wait(5);
            _machine.Resize(first, 2);
            _machine.Resize(second, 2);
        }
    }

    [Fact]
    public void Warning_names_everything_that_will_go_too()
    {
        // Браузер, открытый из программы, уйдёт вместе с ней. Проводник и то, что под ним, это уже другие программы
        _machine.Run(1, Machine.Editor, 3, Old);
        _machine.Run(2, @"C:\Apps\browser.exe", 0.1, TimeSpan.FromHours(4), parent: 1);
        _machine.Run(3, @"C:\Apps\browser.exe", 0.1, TimeSpan.FromHours(3), parent: 2);
        _machine.Run(4, @"C:\Windows\explorer.exe", 0.1, TimeSpan.FromHours(3), parent: 1);
        _machine.Run(5, Other, 0.1, TimeSpan.FromHours(2), parent: 4);
        WaitForWarning();

        Assert.Equal(["browser.exe"], _warnings[^1]!.Others);
    }

    [Fact]
    public async Task After_exit_nobody_is_closed()
    {
        _machine.Run(1, Machine.Editor, 3, Old);
        WaitForWarning();
        Wait(55);
        await _closer.DisposeAsync();
        Assert.False(IsWarned);
        Wait(600);

        Assert.Empty(_machine.Killed);
    }

    private void Wait(double seconds) => _machine.Wait(seconds * Second);

    /// <summary>Правило срабатывает через минуту, и предупреждение появляется в том же кадре.</summary>
    private void WaitForWarning()
    {
        for (var i = 0; i < 20 && !IsWarned; i++)
            Wait(5);
        Assert.True(IsWarned);
    }

    /// <summary>Само закрытие идёт в другом потоке, по настоящим часам.</summary>
    private void WaitForEnd() => Assert.True(SpinWait.SpinUntil(
        () =>
        {
            lock (_finished)
                return _finished.Count > 0 && !IsWarned;
        },
        TimeSpan.FromSeconds(30)));
}
