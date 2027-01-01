using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.App.Tests;

public sealed class RulesViewModelTests : IAsyncDisposable
{
    private const string Chat = @"C:\Apps\Chat\chat.exe";
    private const string Browser = @"C:\Apps\browser.exe";

    private readonly FakePlatform _platform = new();
    private readonly ManualTime _time = new();
    private readonly QueuedUi _ui = new();
    private readonly Notice _notice = new();
    private readonly FakeDialogs _agreed = new(true);
    private readonly RulesViewModel _model;
    private readonly RuleCloser _closer;
    private readonly RuleWatcher _watcher;
    private readonly BackgroundWatcher _background;
    private readonly LaunchGuard _guard;

    public RulesViewModelTests()
    {
        var rules = _platform.Rules;
        _closer = _platform.CreateCloser(_time);
        _watcher = new RuleWatcher(_platform, rules, _platform, rules, rules, _platform.CreateForecaster(), _closer, _time);
        _background = new BackgroundWatcher(_platform, rules, _platform, rules, rules, _platform.CreateSlowForecaster(), _platform.CreateSlowKeeper(_time), _time);
        _guard = _platform.CreateGuard(_time);
        _model = CreateModel(_agreed);
    }

    public ValueTask DisposeAsync()
    {
        _model.Dispose();
        _background.Dispose();
        _watcher.Dispose();
        _ = _guard.DisposeAsync().AsTask();
        return _closer.DisposeAsync();
    }

    [Fact]
    public void Ready_rule_is_on_and_its_numbers_come_from_the_rule_itself()
    {
        _model.SetShown(true);

        Assert.True(_model.IsGrowthOn);
        Assert.Contains("на 2 ГБ за час", RulesViewModel.GrowthAbout, StringComparison.Ordinal);
        Assert.Contains("5 мин", RulesViewModel.GrowthAbout, StringComparison.Ordinal);

        _model.IsGrowthOn = false;
        Assert.False(_platform.Rules.Rules.IsGrowthOn);
    }

    [Fact]
    public void Background_rule_is_on_but_slowing_needs_its_own_permission()
    {
        _model.SetShown(true);

        Assert.True(_model.IsBackgroundOn);
        Assert.StartsWith("Процессор занят на 85% и больше 10 с подряд.", RulesViewModel.BackgroundAbout, StringComparison.Ordinal);
        Assert.Contains("ничего не меняет", RulesViewModel.BackgroundAbout, StringComparison.Ordinal);
        Assert.False(_model.IsSlowingOn);

        _model.IsSlowingOn = true;
        Assert.True(_platform.Rules.Rules is { IsBackgroundOn: true, IsSlowingOn: true });
        _model.IsBackgroundOn = false;
        Assert.Equal((false, true), (_platform.Rules.Rules.IsBackgroundOn, _platform.Rules.Rules.IsGrowthOn));

        _platform.Rules.IsRefused = true;
        _model.IsBackgroundOn = true;
        Assert.False(_model.IsBackgroundOn);
        _model.IsSlowingOn = false;
        Assert.True(_model.IsSlowingOn);
    }

    [Theory]
    [InlineData(SlowResult.Recorded, null, "записал")]
    [InlineData(SlowResult.Slowed, null, "притормозил")]
    [InlineData(SlowResult.Failed, null, "не смог притормозить")]
    [InlineData(SlowResult.Recorded, SlowEnd.Opened, "вернул бы через 50 с")]
    [InlineData(SlowResult.Slowed, SlowEnd.Opened, "вернул через 50 с")]
    [InlineData(SlowResult.Slowed, SlowEnd.Exited, "кончилась через 50 с")]
    public void Real_slowing_is_told_from_the_trial(SlowResult result, SlowEnd? end, string expected)
    {
        _platform.Rules.Write(Trigger("node.exe") with
        {
            Close = null,
            Background = new BackgroundNote
            {
                CpuPercent = 50,
                TotalCpuPercent = 90,
                Slow = SlowForecast.WouldSlow,
                Result = result,
                End = end,
                Lasted = TimeSpan.FromSeconds(end is null ? 0 : 50),
            },
        });
        Open();

        Assert.Equal(expected, Assert.Single(_model.Triggers).DoneText);
    }

    [Fact]
    public void Background_work_is_shown_with_who_started_it()
    {
        var note = new BackgroundNote { CpuPercent = 48.4, TotalCpuPercent = 96.7, StartedBy = "chat.exe", Slow = SlowForecast.WouldSlow };
        _platform.Rules.Write(Trigger("node.exe") with { Close = null, Background = note });
        _platform.Rules.Write(Trigger("node.exe") with
        {
            Close = null,
            Background = note with { End = SlowEnd.CalmedDown, Lasted = TimeSpan.FromSeconds(200) },
        });
        _platform.Rules.Write(Trigger("other.exe"));
        Open();

        _model.Search = "chat";
        Assert.Equal(["node.exe из chat.exe", "node.exe из chat.exe"], _model.Triggers.Select(row => row.NameText));
        Assert.All(_model.Triggers, row => Assert.Equal("процессор 97%, у неё 48%", row.RuleText));
        Assert.Equal([Format.Text(Strings.DoneWouldReturn, "3 мин 20 с"), Strings.DoneRecorded], _model.Triggers.Select(row => row.DoneText));
        Assert.Equal([Strings.EndCalmedDown, Strings.SlowYes], _model.Triggers.Select(row => row.MayText));
    }

    [Fact]
    public void Every_background_reason_has_its_own_words()
    {
        foreach (var slow in Enum.GetValues<SlowForecast>())
            Write(slow, null);
        foreach (var end in Enum.GetValues<SlowEnd>())
            Write(SlowForecast.WouldSlow, end);
        Open();

        var words = _model.Triggers.Select(row => row.MayText).ToList();
        Assert.Equal(Enum.GetValues<SlowForecast>().Length + Enum.GetValues<SlowEnd>().Length, words.Distinct().Count());
        Assert.Equal(Enum.GetValues<SlowForecast>().Length - 1, words.Count(text => text.StartsWith("нет", StringComparison.Ordinal)));

        void Write(SlowForecast slow, SlowEnd? end) => _platform.Rules.Write(Trigger($"{slow}{end}.exe") with
        {
            Close = null,
            Background = new BackgroundNote { CpuPercent = 50, TotalCpuPercent = 90, Slow = slow, End = end },
        });
    }

    [Fact]
    public void Own_rule_is_added_changed_switched_off_and_removed()
    {
        Show((1, "chat.exe", Chat, 3000), (2, "browser.exe", Browser, 5000), (3, "node.exe", @"C:\node.exe", 9000));
        _model.SetShown(true);

        // Самые большие первыми. У node своего правила быть не может: неизвестно, что внутри
        Assert.Equal(["browser.exe", "chat.exe"], _model.Programs.Select(choice => choice.Program.Name));
        Assert.False(_model.AddCommand.CanExecute(null));

        _model.Program = _model.Programs[1];
        Assert.Equal(Strings.RuleAdd, _model.AddText);
        _model.AddCommand.Execute(null);
        var rule = Assert.Single(_platform.Rules.Rules.Limits);
        Assert.Equal((Chat, 4L << 30, TimeSpan.FromMinutes(10), true), (rule.Program.Path, rule.Bytes, rule.HoldFor, rule.IsOn));
        var row = Assert.Single(_model.Limits);
        Assert.Equal("больше 4,0 ГБ дольше 10 мин", row.RuleText);
        Assert.Null(_model.Program);

        // Второе правило для той же программы это изменение первого, и начинают с его чисел
        _model.Size = _model.Sizes[0];
        _model.Program = _model.Programs[1];
        Assert.Equal(Strings.RuleChange, _model.AddText);
        Assert.Equal(4L << 30, _model.Size.Value);
        _model.Duration = _model.Durations[0];
        _model.AddCommand.Execute(null);
        Assert.Equal("больше 4,0 ГБ дольше 1 мин", Assert.Single(_model.Limits).RuleText);
        Assert.Same(row, _model.Limits[0]);

        row.IsOn = false;
        Assert.False(row.IsOn);
        Assert.False(_platform.Rules.Rules.Limits[0].IsOn);

        row.RemoveCommand.Execute(null);
        Assert.Empty(_model.Limits);
        Assert.Empty(_platform.Rules.Rules.Limits);
    }

    [Fact]
    public void Cpu_rule_lives_next_to_the_memory_one_and_cannot_close()
    {
        // Подставной кадр даёт 1% процессора на каждые 10 МБ
        Show((1, "chat.exe", Chat, 400), (2, "browser.exe", Browser, 100));
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1) with { Reaction = RuleReaction.Close });
        _model.SetShown(true);
        _model.Program = _model.Programs[0];
        Assert.Equal(Strings.RuleChange, _model.AddText);

        // Выбор программы остался, а правила про процессор у неё ещё нет
        _model.Kind = RuleKind.Cpu;
        Assert.Equal(("chat.exe", "40%"), (_model.Program?.Program.Name, _model.Program?.NowText));
        Assert.Equal(Strings.RuleAdd, _model.AddText);
        Assert.Equal(30, _model.Share?.Value);
        _model.Duration = _model.Durations[1];
        _model.AddCommand.Execute(null);

        var rules = _platform.Rules.Rules;
        Assert.Equal((30, TimeSpan.FromMinutes(5), true, RuleReaction.Record),
            (rules.CpuLimits[0].Percent, rules.CpuLimits[0].HoldFor, rules.CpuLimits[0].IsOn, rules.CpuLimits[0].Reaction));
        Assert.Equal(RuleReaction.Close, Assert.Single(rules.Limits).Reaction);
        Assert.Equal(["больше 1,0 ГБ дольше 1 мин", "ЦП больше 30% дольше 5 мин"], _model.Limits.Select(row => row.RuleText));

        // Диктор различает кнопки двух правил одной программы
        Assert.Equal(2, _model.Limits.Select(row => row.RemoveText).Distinct().Count());
        Assert.Equal([RuleReaction.Record, RuleReaction.Warn, RuleReaction.Close], _model.Limits[0].Reactions.Select(choice => choice.Value));
        Assert.Equal([RuleReaction.Record, RuleReaction.Warn], _model.Limits[1].Reactions.Select(choice => choice.Value));

        _model.Limits[1].Reaction = RuleReaction.Warn;
        _model.Limits[1].IsOn = false;
        Assert.Empty(_agreed.Asked);
        Assert.Equal((RuleReaction.Warn, false), (_platform.Rules.Rules.CpuLimits[0].Reaction, _platform.Rules.Rules.CpuLimits[0].IsOn));

        // Правят с тех чисел, что есть, и решение «предупреждать» остаётся
        _model.Share = _model.Shares[^1];
        _model.Program = _model.Programs[0];
        Assert.Equal((Strings.RuleChange, 30), (_model.AddText, _model.Share.Value));
        _model.Share = _model.Shares[0];
        _model.AddCommand.Execute(null);
        Assert.Equal((5, RuleReaction.Warn), (_platform.Rules.Rules.CpuLimits[0].Percent, _platform.Rules.Rules.CpuLimits[0].Reaction));

        _model.Limits[1].RemoveCommand.Execute(null);
        Assert.Empty(_platform.Rules.Rules.CpuLimits);
        Assert.Single(_platform.Rules.Rules.Limits);
    }

    [Fact]
    public async Task Ban_asks_first_and_then_lives_in_the_same_list()
    {
        Show((1, "chat.exe", Chat, 400));
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        using var refusing = CreateModel(new FakeDialogs(false));
        foreach (var model in new[] { refusing, _model })
        {
            model.SetShown(true);
            model.Kind = RuleKind.Launch;
            Assert.Equal((Strings.BanAdd, false), (model.AddText, model.AddCommand.CanExecute(null)));
            model.Program = model.Programs[0];
            Assert.Equal((Strings.BanAdd, true), (model.AddText, model.AddCommand.CanExecute(null)));
        }

        await refusing.AddCommand.ExecuteAsync(null);
        Assert.Empty(_platform.Rules.Rules.Bans);

        await _model.AddCommand.ExecuteAsync(null);
        var question = Assert.Single(_agreed.Asked);
        Assert.Equal(("Запретить запуск chat.exe?", Chat, true), (question.Title, question.Path?.Full, question.IsDangerous));
        Assert.True(Assert.Single(_platform.Rules.Rules.Bans).IsOn);
        Assert.Equal(["больше 1,0 ГБ дольше 1 мин", "запуск запрещён"], _model.Limits.Select(row => row.RuleText));
        Assert.Equal([true, false], _model.Limits.Select(row => row.HasReaction));

        // Выключить и снять можно без вопросов
        _model.Limits[1].IsOn = false;
        Assert.False(_platform.Rules.Rules.Bans[0].IsOn);
        _model.Limits[1].RemoveCommand.Execute(null);
        Assert.Empty(_platform.Rules.Rules.Bans);
        Assert.Single(_platform.Rules.Rules.Limits);
        Assert.Single(_agreed.Asked);
    }

    [Fact]
    public async Task Ban_that_vahter_could_not_keep_is_refused_in_words()
    {
        Show((1, "chat.exe", Chat, 400));
        _platform.Rules.Verdict = ProtectionVerdict.Refuse(RefusalReason.Protected);
        _model.SetShown(true);
        _model.Kind = RuleKind.Launch;
        _model.Program = _model.Programs[0];
        await _model.AddCommand.ExecuteAsync(null);

        Assert.Equal("chat.exe: запуск запретить нельзя. <Protected>", _notice.Message);
        Assert.Empty(_agreed.Asked);
        Assert.Empty(_platform.Rules.Rules.Bans);
    }

    [Fact]
    public void Closed_launch_is_shown_with_who_opened_it()
    {
        _platform.Rules.Write(Trigger("game.exe") with
        {
            Close = null,
            Reaction = RuleReaction.Close,
            Step = RuleStep.Closed,
            Launch = new LaunchNote { StartedBy = "launcher.exe" },
        });
        Open();

        var row = Assert.Single(_model.Triggers);
        Assert.Equal(("game.exe из launcher.exe", "запуск запрещён", Strings.DoneClosed, ""), (row.NameText, row.RuleText, row.DoneText, row.MayText));
    }

    [Fact]
    public void Busiest_programs_come_first_for_a_cpu_rule()
    {
        _platform.Paths[Tree.Key(1)] = Chat;
        _platform.Paths[Tree.Key(2)] = Browser;
        var tree = Tree.Of((1, 0, "chat.exe", 400), (2, 0, "browser.exe", 100));
        ShowFrame(tree, root => root.Subtree with { CpuPercent = root.Key.Pid * 10 });
        _model.SetShown(true);
        Assert.Equal(["chat.exe", "browser.exe"], _model.Programs.Select(choice => choice.Program.Name));

        _model.Kind = RuleKind.Cpu;
        Assert.Equal(["browser.exe", "chat.exe"], _model.Programs.Select(choice => choice.Program.Name));
        Assert.Equal(["20%", "10%"], _model.Programs.Select(choice => choice.NowText));
    }

    [Fact]
    public void Cpu_trigger_shows_the_real_load_and_no_answer_about_closing()
    {
        _platform.Rules.Rules = new RuleSet(false, []).With(
            new CpuRule(ProgramIdentity.FromPath(Chat)!, 30, TimeSpan.FromMinutes(1), IsOn: true, RuleReaction.Warn));
        Open();
        for (var second = 0; second <= 100; second += 5)
        {
            Show((1, "chat.exe", Chat, 406));
            _time.Advance(5);
        }

        _ui.RunUntil(() => _model.Triggers.Count == 1);
        var row = _model.Triggers[0];
        Assert.Equal(("chat.exe", "ЦП 41% дольше 1 мин", Strings.DoneWarned, ""),
            (row.NameText, row.RuleText, row.DoneText, row.MayText));
        Assert.Empty(_platform.Calls);
    }

    [Fact]
    public void Choice_survives_new_frames_until_the_program_closes()
    {
        Show((1, "chat.exe", Chat, 3000), (2, "browser.exe", Browser, 5000));
        _model.SetShown(true);
        _model.Program = _model.Programs[1];

        _time.Advance(5);
        Show((1, "chat.exe", Chat, 7000), (2, "browser.exe", Browser, 5000));
        _model.RefreshPrograms();
        Assert.Equal(("chat.exe", "6,8 ГБ"), (_model.Program?.Program.Name, _model.Program?.NowText));

        _time.Advance(5);
        Show((2, "browser.exe", Browser, 5000));
        _model.RefreshPrograms();
        Assert.Null(_model.Program);
    }

    [Fact]
    public void Failed_save_is_told_and_the_tick_goes_back()
    {
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        _model.SetShown(true);
        _platform.Rules.IsRefused = true;
        var isRepainted = false;
        _model.Limits[0].PropertyChanged += (_, e) => isRepainted |= e.PropertyName == nameof(LimitRow.IsOn);

        _model.Limits[0].IsOn = false;
        _model.IsGrowthOn = false;

        Assert.True(_model.Limits[0].IsOn && isRepainted);
        Assert.True(_model.IsGrowthOn);
        Assert.Equal(Strings.RulesNotSaved, _notice.Message);
    }

    [Fact]
    public void Trigger_appears_on_the_open_page_and_nobody_is_touched()
    {
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        _platform.Rules.Focus(FocusSample.Nobody);
        Open();
        Assert.Equal(Strings.RulesNothingYet, _model.EmptyText);

        for (var second = 0; second <= 65; second += 5)
        {
            Show((1, "chat.exe", Chat, 3000));
            _time.Advance(5);
        }

        _ui.RunUntil(() => _model.Triggers.Count == 1);
        var row = _model.Triggers[0];
        Assert.Equal(("chat.exe", "больше 1,0 ГБ дольше 1 мин", "2,9 ГБ", Chat), (row.NameText, row.RuleText, row.CommittedText, row.PathText));
        Assert.Equal((Strings.DoneRecorded, Strings.CloseYes), (row.DoneText, row.MayText));
        Assert.Equal("", _model.EmptyText);
        Assert.Empty(_platform.Calls);
        Assert.False(_notice.IsOpen);
    }

    [Fact]
    public void Every_forecast_has_its_own_words()
    {
        foreach (var close in Enum.GetValues<CloseForecast>())
            _platform.Rules.Write(Trigger($"{close}.exe") with { Close = close, GrowthBytes = 5L << 29 });
        Open();

        Assert.Equal(Enum.GetValues<CloseForecast>().Length, _model.Triggers.Select(row => row.MayText).Distinct().Count());
        Assert.All(_model.Triggers, row => Assert.Equal("выросла на 2,5 ГБ за час", row.RuleText));
        Assert.All(_model.Triggers, row => Assert.Equal(row.NameText != "WouldClose.exe", row.MayText.StartsWith("нет", StringComparison.Ordinal)));
    }

    [Fact]
    public void Closing_starts_only_after_a_separate_yes()
    {
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        _model.SetShown(true);
        Assert.Equal(RuleReaction.Record, _model.GrowthReaction);

        // Предупреждать можно и без вопроса
        _model.GrowthReaction = RuleReaction.Warn;
        _model.Limits[0].Reaction = RuleReaction.Warn;
        Assert.Empty(_agreed.Asked);

        _model.GrowthReaction = RuleReaction.Close;
        _model.Limits[0].Reaction = RuleReaction.Close;
        Assert.Equal((RuleReaction.Close, RuleReaction.Close), (_platform.Rules.Rules.OnGrowth, _platform.Rules.Rules.Limits[0].Reaction));
        Assert.Equal([Strings.AllowCloseAnyTitle, "Разрешить правилу закрывать chat.exe?"], _agreed.Asked.Select(question => question.Title));
        Assert.All(_agreed.Asked, question => Assert.True(question.IsDangerous));

        // Новые числа разрешения не отнимают, а назад к записи вопросов нет
        Show((1, "chat.exe", Chat, 3000));
        _model.RefreshPrograms();
        _model.Program = _model.Programs[0];
        _model.AddCommand.Execute(null);
        Assert.Equal(RuleReaction.Close, _model.Limits[0].Reaction);
        _model.Limits[0].Reaction = RuleReaction.Record;
        Assert.Equal(RuleReaction.Record, _platform.Rules.Rules.Limits[0].Reaction);
        Assert.Equal(2, _agreed.Asked.Count);
    }

    [Fact]
    public void No_leaves_everything_as_it_was()
    {
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        using var model = CreateModel(new FakeDialogs(false));
        model.SetShown(true);
        var isRepainted = false;
        model.Limits[0].PropertyChanged += (_, e) => isRepainted |= e.PropertyName == nameof(LimitRow.Reaction);

        model.GrowthReaction = RuleReaction.Close;
        model.Limits[0].Reaction = RuleReaction.Close;

        Assert.Equal((RuleReaction.Record, RuleReaction.Record), (model.GrowthReaction, model.Limits[0].Reaction));
        Assert.True(isRepainted);
        Assert.Equal((RuleReaction.Record, RuleReaction.Record), (_platform.Rules.Rules.OnGrowth, _platform.Rules.Rules.Limits[0].Reaction));
    }

    [Fact]
    public void Every_end_has_its_own_words()
    {
        foreach (var step in Enum.GetValues<RuleStep>())
            _platform.Rules.Write(Trigger($"{step}.exe") with { Step = step, Reaction = RuleReaction.Close });
        Open();

        Assert.Equal(Enum.GetValues<RuleStep>().Length, _model.Triggers.Select(row => row.DoneText).Distinct().Count());

        // Вопрос «можно ли закрыть» есть только у срабатывания
        Assert.Equal("Triggered.exe", Assert.Single(_model.Triggers, row => row.MayText.Length > 0).NameText);
    }

    [Fact]
    public void Newest_come_first_and_search_narrows_them()
    {
        _platform.Rules.Write(Trigger("chat.exe"));
        _platform.Rules.Write(Trigger("browser.exe") with { ProgramPath = Browser });
        Open();
        Assert.Equal(["browser.exe", "chat.exe"], _model.Triggers.Select(row => row.NameText));

        _model.Search = @"apps\bro";
        Assert.Equal("browser.exe", Assert.Single(_model.Triggers).NameText);
        _model.Search = "такого нет";
        Assert.Contains("такого нет", _model.EmptyText, StringComparison.Ordinal);
    }

    [Fact]
    public void Closed_page_does_not_read_the_disk()
    {
        Open();
        var reads = _platform.Rules.Reads;
        _model.SetShown(false);
        _platform.Rules.Rules = RuleSet.Default.With(Limit(Chat, 1));
        for (var second = 0; second <= 65; second += 5)
        {
            Show((1, "chat.exe", Chat, 3000));
            _time.Advance(5);
        }

        _ui.RunUntil(() => _ui.IsIdle);
        Assert.Equal(reads, _platform.Rules.Reads);

        // Открыли снова: всё на месте
        _model.SetShown(true);
        _ui.RunUntil(() => _model.Triggers.Count == 1);
    }

    private RulesViewModel CreateModel(IDialogs dialogs) => new(
        _platform.Rules, _platform.Rules, _watcher, _closer, _background, _guard, new NoIcons(), dialogs, _notice,
        reason => $"<{reason}>", _ui, _time);

    private static LimitRule Limit(string path, int minutes) =>
        new(ProgramIdentity.FromPath(path)!, 1L << 30, TimeSpan.FromMinutes(minutes), IsOn: true);

    private static RuleTrigger Trigger(string name) => new()
    {
        AtUtc = DateTime.UtcNow,
        ProgramName = name,
        PrivateBytes = 1,
        WorkingSetBytes = 1,
        Close = CloseForecast.WouldClose,
    };

    private void Open()
    {
        _model.SetShown(true);
        _ui.RunUntil(() => _platform.Rules.Reads > 0 && (_model.EmptyText.Length > 0 || _model.Triggers.Count > 0));
    }

    private void Show(params (int Pid, string Name, string Path, int Megabytes)[] programs)
    {
        foreach (var (pid, _, path, _) in programs)
            _platform.Paths[Tree.Key(pid)] = path;
        ShowFrame(Tree.Of([.. programs.Select(program => (program.Pid, 0, program.Name, program.Megabytes))]), root => root.Subtree);
    }

    private void ShowFrame(ProcessTree tree, Func<ProcessNode, ProcessMetrics> totalOf) =>
        _platform.Show(new MonitorFrame(
            DateTime.UtcNow,
            tree,
            [.. tree.Roots.Select(root => new ProgramSummary
            {
                Id = root.Key.ToString(),
                ImageName = root.Sample.ImageName,
                Roots = [root.Key],
                ProcessCount = 1,
                Total = totalOf(root),
            })],
            new MemoryStatus(100, 5, 50, 100),
            new MemoryPressure(PressureLevel.Low, PressureLevel.Normal, [])));
}
