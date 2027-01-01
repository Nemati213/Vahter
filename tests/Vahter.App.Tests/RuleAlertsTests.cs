using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Actions;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Usage;

namespace Vahter.App.Tests;

public sealed class RuleAlertsTests : IAsyncDisposable
{
    private const string Chat = @"C:\Apps\chat.exe";

    private readonly FakePlatform _platform = new();
    private readonly ManualTime _time = new();
    private readonly QueuedUi _ui = new();
    private readonly Notice _notice = new();
    private readonly FakeCloseWarning _view = new();
    private readonly TrayPresence _tray;
    private readonly RuleCloser _closer;
    private readonly RuleWatcher _watcher;
    private readonly LaunchGuard _guard;
    private readonly RuleAlerts _alerts;

    public RuleAlertsTests()
    {
        _platform.Tray.IsAvailable = true;
        _tray = new TrayPresence(_platform.Tray, _platform.Settings, new FakeDialogs(true), _ui, _time);
        _tray.Start();
        _closer = _platform.CreateCloser(_time);
        _watcher = new RuleWatcher(
            _platform, _platform.Rules, _platform, _platform.Rules, _platform.Rules, _platform.CreateForecaster(), _closer, _time);
        _guard = _platform.CreateGuard(_time);
        _alerts = new RuleAlerts(_watcher, _closer, _guard, _tray, _view, _notice, _ui);
        _platform.Rules.Focus(FocusSample.Nobody);
        _platform.Paths[Tree.Key(1)] = Chat;
        _platform.Plan = new TreePlan(Tree.Key(1), ProtectionVerdict.Allow, []);
    }

    public async ValueTask DisposeAsync()
    {
        _alerts.Dispose();
        _watcher.Dispose();
        _tray.Dispose();
        await _guard.DisposeAsync();
        await _closer.DisposeAsync();
    }

    [Fact]
    public void Recording_rule_says_nothing()
    {
        Work(RuleReaction.Record, seconds: 300);

        Assert.Empty(_platform.Tray.Notified);
        Assert.Null(_view.Shown);
        Assert.False(_notice.IsOpen);
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public void Warning_rule_notifies_once_and_closes_nobody()
    {
        Work(RuleReaction.Warn, seconds: 300);

        Assert.Equal("chat.exe: больше 1,0 ГБ дольше 1 мин. Выделено 2,9 ГБ, в оперативке 2,9 ГБ.", Assert.Single(_platform.Tray.Notified));
        Assert.Null(_view.Shown);
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public void Cpu_warning_tells_the_load_and_not_the_memory()
    {
        // Подставной кадр даёт 1% процессора на каждые 10 МБ
        Work(new CpuRule(ProgramIdentity.FromPath(Chat)!, 30, TimeSpan.FromMinutes(1), IsOn: true, RuleReaction.Warn), seconds: 300, megabytes: 406);

        Assert.Equal("chat.exe: ЦП 41% дольше 1 мин. Предел в правиле 30%.", Assert.Single(_platform.Tray.Notified));
        Assert.Null(_view.Shown);
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public void Closed_launch_is_told_at_once_and_without_the_warning_window()
    {
        _platform.RootAnswer = ActionResult.Done;
        Launch();
        _ui.RunUntil(() => _platform.Tray.Notified.Count == 1);

        Assert.Equal(Strings.BanClosedText, _platform.Tray.Notified[0]);
        Assert.Equal(["killtree 1 False"], _platform.Calls);
        Assert.Null(_view.Shown);
    }

    [Fact]
    public void Launch_that_could_not_be_closed_is_not_called_closed()
    {
        _platform.RootAnswer = ActionResult.AccessDenied;
        Launch();
        _ui.RunUntil(() => _platform.Tray.Notified.Count == 1);

        Assert.Equal(Strings.BanNotClosedText, _platform.Tray.Notified[0]);
    }

    [Fact]
    public void Without_the_icon_the_window_says_it()
    {
        _platform.Tray.Dispose();
        Work(RuleReaction.Warn, seconds: 70);

        Assert.Contains(Strings.RuleAlertTitle, _notice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Closing_rule_shows_the_window_first_and_the_result_after()
    {
        Work(RuleReaction.Close, seconds: 70);
        Assert.Equal("chat.exe", _view.Shown?.ProgramName);
        Assert.Empty(_platform.Calls);
        Assert.Empty(_platform.Tray.Notified);

        Work(RuleReaction.Close, seconds: 60);
        _ui.RunUntil(() => _platform.Tray.Notified.Count == 1 && _view.Shown is null);
        Assert.Equal(["killtree 1 False"], _platform.Calls);
        Assert.Contains("Памяти не хватало", _platform.Tray.Notified[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Failure_is_not_called_a_success()
    {
        _platform.RootAnswer = ActionResult.AccessDenied;
        Work(RuleReaction.Close, seconds: 130);

        _ui.RunUntil(() => _platform.Tray.Notified.Count == 1);
        Assert.Contains("записано в журнале", _platform.Tray.Notified[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Button_really_cancels()
    {
        Work(RuleReaction.Close, seconds: 70);
        _view.Cancel();
        Work(RuleReaction.Close, seconds: 300);

        Assert.Null(_view.Shown);
        Assert.Empty(_platform.Calls);
        Assert.Empty(_platform.Tray.Notified);
        Assert.False(_notice.IsOpen);
    }

    [Fact]
    public void Closed_vahter_takes_its_window_away()
    {
        Work(RuleReaction.Close, seconds: 70);
        _alerts.Dispose();
        Assert.Null(_view.Shown);

        // То, что уже стояло в очереди, окно не вернёт
        Work(RuleReaction.Warn, seconds: 300);
        Assert.Empty(_platform.Tray.Notified);
    }

    /// <summary>Сначала кадр без программы, потом её запустили.</summary>
    private void Launch()
    {
        _platform.Rules.Rules = new RuleSet(false, []).With(new BanRule(ProgramIdentity.FromPath(Chat)!, IsOn: true));
        var started = Tree.Key(1).StartedAtUtc;
        foreach (var tree in new[] { Tree.Of((7, 0, "other.exe", 1)), Tree.Of((7, 0, "other.exe", 1), (1, 0, "chat.exe", 300)) })
        {
            _platform.Show(new MonitorFrame(started, tree, [], new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
            _time.Advance(1);
        }
    }

    private void Work(RuleReaction reaction, int seconds) =>
        Work(new LimitRule(ProgramIdentity.FromPath(Chat)!, 1L << 30, TimeSpan.FromMinutes(1), IsOn: true, reaction), seconds, megabytes: 3000);

    private void Work(OwnRule rule, int seconds, int megabytes)
    {
        _platform.Rules.Rules = new RuleSet(false, []).With(rule);
        for (var second = 0; second < seconds; second += 5)
        {
            var tree = Tree.Of((1, 0, "chat.exe", megabytes));
            var program = new ProgramSummary
            {
                Id = "chat",
                ImageName = "chat.exe",
                Roots = [Tree.Key(1)],
                ProcessCount = 1,
                Total = tree.Roots[0].Subtree,
            };
            _platform.Show(new MonitorFrame(
                DateTime.UtcNow, tree, [program], new MemoryStatus(100, 5, 50, 100), new MemoryPressure(PressureLevel.Low, PressureLevel.Normal, [])));
            _time.Advance(5);
        }

        _ui.RunUntil(() => _ui.IsIdle);
    }
}
