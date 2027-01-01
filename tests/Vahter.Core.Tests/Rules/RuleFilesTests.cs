using Vahter.Core.Rules;
using Vahter.Core.Tests.Journal;

namespace Vahter.Core.Tests.Rules;

public sealed class RuleFilesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _path;

    public RuleFilesTests() => _path = _folder.PathTo("rules.json");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Without_a_file_only_ready_rules_are_on()
    {
        var rules = new JsonRuleStore(_path).Get();

        Assert.True(rules is { IsGrowthOn: true, IsBackgroundOn: true, IsSlowingOn: false });
        Assert.Empty(rules.Limits);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Rules_survive_a_restart()
    {
        var first = Machine.Limit(Machine.Editor, 2, 10);
        var second = Machine.Limit(@"D:\Игры\игра.exe", 6, 5, isOn: false, RuleReaction.Close);
        Assert.True(new JsonRuleStore(_path).TrySet(new RuleSet(false, [first, second], RuleReaction.Warn, IsBackgroundOn: false)));

        var rules = new JsonRuleStore(_path).Get();

        Assert.Equal((false, RuleReaction.Warn, false), (rules.IsGrowthOn, rules.OnGrowth, rules.IsBackgroundOn));
        Assert.Equal([first, second], rules.Limits);
        Assert.Equal(_path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!)));
    }

    [Fact]
    public void Rules_from_the_trial_version_still_only_record()
    {
        File.WriteAllText(_path, """
            {"isGrowthOn":true,"limits":[{"program":{"key":"K","name":"n.exe","path":"C:\\n.exe"},"bytes":5,"holdFor":"00:10:00","isOn":true}]}
            """);

        var rules = new JsonRuleStore(_path).Get();

        Assert.Equal((true, RuleReaction.Record, true), (rules.IsGrowthOn, rules.OnGrowth, rules.IsBackgroundOn));
        Assert.Equal(RuleReaction.Record, Assert.Single(rules.Limits).Reaction);

        // Правил про процессор тогда не было, и это не ошибка в файле
        Assert.Empty(rules.CpuLimits);
        Assert.Empty(rules.EcoPrograms);
        Assert.Empty(rules.Bans);

        // Проба была включена, но менять приоритеты никто не разрешал
        Assert.False(rules.IsSlowingOn);
        Assert.False(File.Exists(_path + ".bad"));
    }

    [Fact]
    public void Permission_that_is_not_understood_is_no_permission()
    {
        new JsonRuleStore(_path).TrySet(new RuleSet(true, [Machine.Limit(Machine.Editor, 2, 10, reaction: (RuleReaction)7)], (RuleReaction)9));

        var rules = new JsonRuleStore(_path).Get();

        Assert.Equal((RuleReaction.Record, RuleReaction.Record), (rules.OnGrowth, Assert.Single(rules.Limits).Reaction));
    }

    [Fact]
    public void One_program_has_one_rule()
    {
        var rules = RuleSet.Default.With(Machine.Limit(Machine.Editor, 2, 10)).With(Machine.Limit(@"D:\b.exe", 1, 1));
        var changed = Machine.Limit(Machine.Editor.ToUpperInvariant(), 4, 30);

        Assert.Equal([changed, rules.Limits[1]], rules.With(changed).Limits);
        Assert.Equal([rules.Limits[1]], rules.Without(changed.Key).Limits);
    }

    [Fact]
    public void Rules_about_memory_and_cpu_do_not_replace_each_other()
    {
        var memory = Machine.Limit(Machine.Editor, 2, 10);
        var cpu = Machine.Cpu(Machine.Editor, 30, 5);
        var rules = RuleSet.Default.With(memory).With(cpu);
        Assert.Equal((memory, cpu), (rules.Find(memory.Key), rules.Find(cpu.Key)));

        var changed = Machine.Cpu(Machine.Editor.ToUpperInvariant(), 50, 1);
        Assert.Equal([changed], rules.With(changed).CpuLimits);
        Assert.Equal([memory], rules.With(changed).Limits);

        Assert.Equal((1, 0), (rules.Without(cpu.Key).Limits.Count, rules.Without(cpu.Key).CpuLimits.Count));
        Assert.Equal((0, 1), (rules.Without(memory.Key).Limits.Count, rules.Without(memory.Key).CpuLimits.Count));
    }

    [Fact]
    public void Cpu_rules_survive_a_restart_but_never_get_permission_to_close()
    {
        var first = Machine.Cpu(Machine.Editor, 6.5, 10, reaction: RuleReaction.Warn);
        var second = Machine.Cpu(@"D:\Игры\игра.exe", 50, 5, isOn: false);
        var closing = Machine.Cpu(@"D:\c.exe", 50, 5, reaction: RuleReaction.Close);
        var always = Machine.Cpu(@"D:\d.exe", 0, 5);
        var atOnce = Machine.Cpu(@"D:\e.exe", 50, 0);
        Assert.True(new JsonRuleStore(_path).TrySet(
            RuleSet.Default.With(first).With(second).With(closing).With(always).With(atOnce)));

        Assert.Equal([first, second, closing with { Reaction = RuleReaction.Record }], new JsonRuleStore(_path).Get().CpuLimits);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"isGrowthOn\":true,\"limits\":null}")]
    [InlineData("{\"isGrowthOn\":true,\"limits\":[{\"program\"")]
    public void Broken_file_is_set_aside(string content)
    {
        File.WriteAllText(_path, content);
        var store = new JsonRuleStore(_path);

        Assert.Same(RuleSet.Default, store.Get());
        Assert.Equal(content, File.ReadAllText(_path + ".bad"));
        Assert.True(store.TrySet(new RuleSet(false, [])));
    }

    [Fact]
    public void Rule_that_would_fire_on_everything_is_dropped()
    {
        var good = Machine.Limit(Machine.Editor, 2, 10);
        new JsonRuleStore(_path).TrySet(new RuleSet(true, [good with { Bytes = 0 }, good with { HoldFor = TimeSpan.Zero }, good, good]));

        Assert.Equal(good, Assert.Single(new JsonRuleStore(_path).Get().Limits));
    }

    [Fact]
    public void Unreadable_file_is_not_overwritten()
    {
        var rules = new RuleSet(false, [Machine.Limit(Machine.Editor, 2, 10)]);
        Assert.True(new JsonRuleStore(_path).TrySet(rules));
        var store = new JsonRuleStore(_path);

        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True(store.Get().IsGrowthOn);
            Assert.False(store.TrySet(RuleSet.Default));
        }

        Assert.Equal(rules.Limits, store.Get().Limits);
    }

    [Fact]
    public void Failed_write_keeps_the_old_rules()
    {
        var file = _folder.PathTo("file");
        File.WriteAllText(file, "x");
        var store = new JsonRuleStore(Path.Combine(file, "rules.json"));

        Assert.False(store.TrySet(new RuleSet(false, [])));
        Assert.True(store.Get().IsGrowthOn);
    }

    [Fact]
    public void Background_note_comes_back_whole()
    {
        var log = new JsonLinesRuleLog(_folder.PathTo("rules-log.jsonl"));
        var start = new RuleTrigger
        {
            AtUtc = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc),
            ProgramName = "node.exe",
            HeldFor = BackgroundRule.BusyFor,
            PrivateBytes = 7,
            WorkingSetBytes = 3,
            Background = new BackgroundNote { CpuPercent = 48.6, TotalCpuPercent = 97, StartedBy = "чат.exe", Slow = SlowForecast.WouldSlow },
        };
        var end = start with
        {
            Background = start.Background with { Result = SlowResult.Slowed, End = SlowEnd.Opened, Lasted = TimeSpan.FromSeconds(95) },
        };
        log.Write(start);
        log.Write(end);

        Assert.Equal([end, start], log.ReadRecent(10));
        Assert.Null(log.ReadRecent(1)[0].Close);
    }

    [Fact]
    public void Note_from_the_trial_version_is_still_read()
    {
        var path = _folder.PathTo("rules-log.jsonl");
        File.WriteAllText(path, """
            {"atUtc":"2026-12-28T00:36:20Z","programName":"node.exe","heldFor":"00:00:10","growthBytes":0,"privateBytes":7,"workingSetBytes":3,"reaction":"Record","step":"Triggered","background":{"cpuPercent":61.1,"totalCpuPercent":97,"startedBy":"sh.exe","slow":"WouldSlow","end":"CalmedDown","lasted":"00:06:47"}}
            """);

        var note = Assert.Single(new JsonLinesRuleLog(path).ReadRecent(10)).Background!;
        Assert.Equal((SlowResult.Recorded, SlowEnd.CalmedDown), (note.Result, note.End));
    }

    [Fact]
    public void Eco_programs_survive_a_restart_and_nobody_has_it_by_default()
    {
        Assert.Empty(new JsonRuleStore(_path).Get().EcoPrograms);
        var game = new EcoProgram("K", "игра.exe", IsOneRun: false, @"D:\Игры\игра.exe");
        var run = new EcoProgram("5:77", "node.exe", IsOneRun: true);
        Assert.True(new JsonRuleStore(_path).TryUpdate(rules => rules with { EcoPrograms = [game, run, game] }));

        Assert.Equal([game, run], new JsonRuleStore(_path).Get().EcoPrograms);
    }

    [Fact]
    public void Bans_survive_a_restart_and_live_next_to_other_rules()
    {
        var memory = Machine.Limit(Machine.Editor, 2, 10);
        var on = Machine.Ban(Machine.Editor);
        var off = Machine.Ban(@"D:\Игры\игра.exe", isOn: false);
        Assert.Empty(new JsonRuleStore(_path).Get().Bans);
        Assert.True(new JsonRuleStore(_path).TrySet(RuleSet.Default.With(memory).With(on).With(off).With(off)));

        var rules = new JsonRuleStore(_path).Get();
        Assert.Equal([on, off], rules.Bans);
        Assert.Equal((memory, off), (rules.Find(memory.Key), rules.Find(off.Key)));
        Assert.Equal([off], rules.Without(on.Key).Bans);
        Assert.Equal([memory], rules.Without(on.Key).Limits);
    }

    [Fact]
    public void Updates_from_different_threads_do_not_lose_each_other()
    {
        var store = new JsonRuleStore(_path);
        Parallel.For(0, 40, i => Assert.True(store.TryUpdate(rules => rules with
        {
            EcoPrograms = [.. rules.EcoPrograms, new EcoProgram($"K{i}", "a.exe", IsOneRun: false)],
        })));

        Assert.Equal(40, new JsonRuleStore(_path).Get().EcoPrograms.Count);
    }

    [Fact]
    public void Cpu_and_launch_notes_come_back_whole()
    {
        var log = new JsonLinesRuleLog(_folder.PathTo("rules-log.jsonl"));
        var trigger = new RuleTrigger
        {
            AtUtc = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc),
            ProgramName = "игра.exe",
            HeldFor = TimeSpan.FromMinutes(5),
            PrivateBytes = 7,
            WorkingSetBytes = 3,
            Reaction = RuleReaction.Warn,
            Cpu = new CpuNote { LimitPercent = 30, AveragePercent = 41.3 },
        };
        var ban = trigger with { Cpu = null, Step = RuleStep.Closed, Launch = new LaunchNote { StartedBy = "лаунчер.exe" } };
        log.Write(trigger);
        log.Write(ban);

        Assert.Equal([ban, trigger], log.ReadRecent(10));
    }

    [Fact]
    public void Triggers_come_back_whole_and_newest_first()
    {
        var log = new JsonLinesRuleLog(_folder.PathTo("rules-log.jsonl"));
        var growth = new RuleTrigger
        {
            AtUtc = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc),
            ProgramName = "игра.exe",
            ProgramPath = @"D:\Игры\игра.exe",
            HeldFor = GrowthRule.HoldFor,
            GrowthBytes = 5,
            PrivateBytes = 7,
            WorkingSetBytes = 3,
            Close = CloseForecast.InUse,
        };
        var limit = growth with { LimitBytes = 6, GrowthBytes = 0, ProgramPath = null, Close = CloseForecast.Protected, Reaction = RuleReaction.Close, Step = RuleStep.Cancelled };
        log.Write(growth);
        File.AppendAllText(_folder.PathTo("rules-log.jsonl"), "мусор\n{}\nnull\n");

        // Строка пробной версии: полей о действии в ней ещё нет
        File.AppendAllText(_folder.PathTo("rules-log.jsonl"), """
            {"atUtc":"2026-12-27T08:46:17Z","programName":"old.exe","heldFor":"00:05:00","growthBytes":5,"privateBytes":7,"workingSetBytes":3,"close":"InUse"}

            """);
        log.Write(limit);

        var recent = log.ReadRecent(10);
        Assert.Equal([limit, growth], [recent[0], recent[2]]);
        Assert.Equal(("old.exe", RuleReaction.Record, RuleStep.Triggered), (recent[1].ProgramName, recent[1].Reaction, recent[1].Step));
        Assert.Contains("игра.exe", File.ReadAllText(_folder.PathTo("rules-log.jsonl")), StringComparison.Ordinal);
    }
}
