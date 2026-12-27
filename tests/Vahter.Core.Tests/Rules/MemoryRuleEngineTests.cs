using Vahter.Core.Processes;
using Vahter.Core.Rules;

namespace Vahter.Core.Tests.Rules;

public sealed class MemoryRuleEngineTests : IAsyncDisposable
{
    private static readonly TimeSpan Old = TimeSpan.FromHours(5);

    private readonly Machine _machine = new();
    private readonly MemoryRuleEngine _engine;
    private readonly List<RuleMatch> _matches = [];

    public MemoryRuleEngineTests() => _engine = new MemoryRuleEngine(_machine.Time);

    public ValueTask DisposeAsync() => _machine.DisposeAsync();

    [Fact]
    public void Growth_fires_once_it_has_held_and_only_again_after_as_much_more()
    {
        var key = Run(1);
        Wait(1);
        _machine.Resize(key, 3.1);
        Wait(4.9);
        Assert.Empty(_matches);

        Wait(0.2);
        var match = Assert.Single(_matches);
        Assert.Null(match.Limit);
        Assert.Equal(Machine.Gigabytes(3.1) - Machine.Gigabytes(1), match.GrowthBytes);

        // Осталась большой, но дальше не растёт
        Wait(120);
        Assert.Single(_matches);

        _machine.Resize(key, 5.2);
        Wait(6);
        Assert.Equal(2, _matches.Count);
    }

    [Fact]
    public void Big_but_steady_program_is_not_growing()
    {
        Run(3.1);
        Wait(180);

        Assert.Empty(_matches);
    }

    [Fact]
    public void Slow_growth_is_measured_from_the_lowest_place_of_the_last_hour()
    {
        // Полтора гигабайта в час не рост, а два с половиной уже да
        var key = Run(1);
        Grow(key, from: 1, perHour: 1.5, hours: 4);
        Assert.Empty(_matches);

        Grow(key, from: 7, perHour: 2.5, hours: 1.1);
        Assert.Single(_matches);
    }

    [Fact]
    public void Short_spike_does_not_count()
    {
        var key = Run(1);
        for (var i = 0; i < 5; i++)
        {
            _machine.Resize(key, 6);
            Wait(4);
            _machine.Resize(key, 1);
            Wait(1);
        }

        Assert.Empty(_matches);
    }

    [Fact]
    public void Program_that_has_just_started_is_only_settling()
    {
        var key = _machine.Run(1, Machine.Editor, 0.1, TimeSpan.Zero);
        Wait(2);
        _machine.Resize(key, 4);
        Wait(60);
        Assert.Empty(_matches);

        // А вырасти после этого она уже может
        _machine.Resize(key, 6.1);
        Wait(6);
        Assert.Single(_matches);
    }

    [Fact]
    public void Limit_fires_once_until_the_program_shrinks_or_restarts()
    {
        var rule = Machine.Limit(Machine.Editor, 2, minutes: 10);
        _machine.Rules = new RuleSet(false, [rule]);
        var key = Run(3);
        Wait(9.9);
        Assert.Empty(_matches);
        Wait(0.2);
        Assert.Same(rule, Assert.Single(_matches).Limit);

        // Чуть ниже предела это ещё не «уменьшилась»: на границе правило мигало бы
        _machine.Resize(key, 1.9);
        Wait(1);
        _machine.Resize(key, 3);
        Wait(30);
        Assert.Single(_matches);

        _machine.Resize(key, 1.7);
        Wait(1);
        _machine.Resize(key, 3);
        Wait(11);
        Assert.Equal(2, _matches.Count);

        _machine.Close(key);
        Wait(1);
        Run(3);
        Wait(11);
        Assert.Equal(3, _matches.Count);
    }

    [Fact]
    public void Dip_below_the_limit_starts_the_wait_again()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, minutes: 10)]);
        var key = Run(3);
        Wait(9);
        _machine.Resize(key, 1.99);
        Wait(0.1);
        _machine.Resize(key, 3);
        Wait(9);
        Assert.Empty(_matches);

        Wait(1.2);
        Assert.Single(_matches);
    }

    [Fact]
    public void Changed_rule_starts_from_the_beginning_and_switched_off_one_is_silent()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, 10, isOn: false)]);
        Run(3);
        Wait(30);
        Assert.Empty(_matches);

        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, 10)]);
        Wait(9);
        Assert.Empty(_matches);
        Wait(1.2);
        Assert.Single(_matches);

        _machine.Rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2.5, 5)]);
        Wait(5.2);
        Assert.Equal(2, _matches.Count);
    }

    [Fact]
    public void Sleep_is_not_time_spent_above_the_limit()
    {
        _machine.Rules = new RuleSet(true, [Machine.Limit(Machine.Editor, 2, minutes: 10)]);
        var key = Run(1);
        Wait(1);
        _machine.Resize(key, 3.5);
        Wait(3);

        // Восемь часов замеров не было. Что держалось всё это время, неизвестно
        _machine.Time.Advance(TimeSpan.FromHours(8));
        Wait(4);
        Assert.Empty(_matches);

        Wait(6.2);
        Assert.NotNull(Assert.Single(_matches).Limit);
    }

    [Fact]
    public void Switched_off_growth_remembers_nothing()
    {
        var key = Run(1);
        Wait(5);
        _machine.Rules = new RuleSet(false, []);
        Wait(5);
        _machine.Resize(key, 4);
        Wait(10);
        _machine.Rules = RuleSet.Default;
        Wait(30);

        Assert.Empty(_matches);
    }

    [Fact]
    public void Rule_follows_the_program_through_an_update()
    {
        _machine.Rules = new RuleSet(false, [Machine.Limit(@"C:\Apps\Chat\1.0.5\chat.exe", 2, minutes: 5)]);

        // Рядом старая и новая версии: вместе они выше предела, порознь нет
        _machine.Run(1, @"C:\Apps\Chat\1.0.5\chat.exe", 1.2, Old);
        _machine.Run(2, @"C:\Apps\Chat\1.0.6\chat.exe", 1.2, TimeSpan.FromMinutes(1));
        Wait(5.2);

        var program = Assert.Single(_matches).Program;
        Assert.Equal([1, 2], program.Roots.Select(root => root.Pid));
        Assert.Equal(2 * Machine.Gigabytes(1.2), program.PrivateBytes);
    }

    private ProcessKey Run(double gigabytes) => _machine.Run(1, Machine.Editor, gigabytes, Old);

    private void Wait(double minutes)
    {
        for (var passed = 0.0; passed < minutes * 60 - 0.001; passed += 5)
        {
            _machine.Time.Advance(TimeSpan.FromSeconds(5));
            _matches.AddRange(_engine.Evaluate(_machine.Programs(), _machine.Rules, _machine.Time.Now));
        }
    }

    private void Grow(ProcessKey key, double from, double perHour, double hours)
    {
        for (var minute = 0; minute < hours * 60; minute++)
        {
            _machine.Resize(key, from + (perHour * minute / 60));
            Wait(1);
        }
    }
}
