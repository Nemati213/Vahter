using Vahter.Core.Processes;
using Vahter.Core.Rules;

namespace Vahter.Core.Tests.Rules;

public sealed class CpuRuleEngineTests : IAsyncDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);

    private readonly Machine _machine = new();
    private readonly CpuRuleEngine _engine;
    private readonly List<CpuMatch> _matches = [];
    private CpuRule _rule = Machine.Cpu(Machine.Editor, 30, minutes: 5);

    public CpuRuleEngineTests()
    {
        _engine = new CpuRuleEngine(_machine.Time);
        _machine.FrameReady += frame =>
            _matches.AddRange(_engine.Evaluate(WatchedProgram.From(frame.Programs, _machine.PathOf), [_rule]));
        _machine.Show();
    }

    public ValueTask DisposeAsync() => _machine.DisposeAsync();

    [Fact]
    public void Steady_load_fires_once_and_tells_how_much_it_was()
    {
        Run(41);
        Wait(4.9);
        Assert.Empty(_matches);

        Wait(0.7);
        var match = Assert.Single(_matches);
        Assert.Same(_rule, match.Rule);
        Assert.Equal(41, match.AveragePercent, 3);

        Wait(120);
        Assert.Single(_matches);
    }

    [Fact]
    public void Load_below_the_limit_is_silent()
    {
        Run(29);
        Wait(60);

        Assert.Empty(_matches);
    }

    [Fact]
    public void Short_breather_does_not_start_the_wait_again()
    {
        // Каждые полминуты десять секунд отдыха: в среднем 40 процентов
        var key = Run(60);
        for (var i = 0; i < 12; i++)
        {
            _machine.Load(key, 60);
            _machine.Wait(TimeSpan.FromSeconds(20));
            _machine.Load(key, 0);
            _machine.Wait(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(40, Assert.Single(_matches).AveragePercent, 0);
    }

    [Fact]
    public void Short_spikes_do_not_add_up_to_a_load()
    {
        var key = Run(0);
        for (var i = 0; i < 60; i++)
        {
            _machine.Load(key, 100);
            _machine.Wait(TimeSpan.FromSeconds(5));
            _machine.Load(key, 0);
            _machine.Wait(TimeSpan.FromSeconds(25));
        }

        Assert.Empty(_matches);
    }

    [Fact]
    public void Real_pause_starts_the_wait_again()
    {
        var key = Run(50);
        Wait(4);
        _machine.Load(key, 0);
        Wait(1);
        _machine.Load(key, 50);
        Wait(4.4);
        Assert.Empty(_matches);

        Wait(1.2);
        Assert.Single(_matches);
    }

    [Fact]
    public void It_speaks_again_only_after_a_long_calm()
    {
        var key = Run(50);
        Wait(6);
        Assert.Single(_matches);

        _machine.Load(key, 0);
        Wait(4);
        _machine.Load(key, 50);
        Wait(20);
        Assert.Single(_matches);

        _machine.Load(key, 0);
        Wait(6);
        _machine.Load(key, 50);
        Wait(6.1);
        Assert.Equal(2, _matches.Count);
    }

    [Fact]
    public void Restarted_program_starts_from_the_beginning()
    {
        var key = Run(50);
        Wait(6);
        _machine.Close(key);
        Wait(0.5);
        Run(50, pid: 2);
        Wait(4.9);
        Assert.Single(_matches);

        Wait(1.2);
        Assert.Equal(2, _matches.Count);
    }

    [Fact]
    public void Changed_rule_starts_from_the_beginning_and_switched_off_one_is_silent()
    {
        _rule = _rule with { IsOn = false };
        Run(50);
        Wait(30);
        Assert.Empty(_matches);

        _rule = _rule with { IsOn = true };
        Wait(4.9);
        Assert.Empty(_matches);
        Wait(0.7);
        Assert.Single(_matches);

        _rule = _rule with { Percent = 45 };
        Wait(4.9);
        Assert.Single(_matches);
        Wait(0.7);
        Assert.Equal(2, _matches.Count);
    }

    [Fact]
    public void Sleep_is_not_time_spent_above_the_limit()
    {
        Run(50);
        Wait(4);
        _machine.Wait(TimeSpan.FromHours(8), TimeSpan.FromHours(8));
        Wait(4.9);
        Assert.Empty(_matches);

        Wait(0.7);
        Assert.Single(_matches);
    }

    [Fact]
    public void Whole_program_counts_with_its_children_and_both_versions()
    {
        // Порознь все трое ниже предела
        _rule = Machine.Cpu(@"C:\Apps\Chat\1.0.5\chat.exe", 30, minutes: 5);
        _machine.Load(_machine.Run(1, @"C:\Apps\Chat\1.0.5\chat.exe", 1, Old), 12);
        _machine.Load(_machine.Run(2, @"C:\Apps\Chat\1.0.5\helper.exe", 1, TimeSpan.FromHours(1), parent: 1), 13);
        _machine.Load(_machine.Run(3, @"C:\Apps\Chat\1.0.6\chat.exe", 1, TimeSpan.FromMinutes(1)), 14);
        Wait(5.6);

        Assert.Equal(39, Assert.Single(_matches).AveragePercent, 3);
    }

    private ProcessKey Run(double percent, int pid = 1)
    {
        var key = _machine.Run(pid, Machine.Editor, 1, Old);
        _machine.Load(key, percent);
        return key;
    }

    private void Wait(double minutes) => _machine.Wait(TimeSpan.FromMinutes(minutes));
}
