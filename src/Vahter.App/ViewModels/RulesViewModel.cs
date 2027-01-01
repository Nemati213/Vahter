using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.History;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Правила и то, что они сделали. Предупреждать и закрывать разрешает человек, каждому правилу отдельно.</summary>
public sealed partial class RulesViewModel : ObservableObject, IRowsPage, IDisposable
{
    private const int MaxTriggers = 200;
    private const long Gigabyte = 1L << 30;

    private readonly IRuleStore _store;
    private readonly IRuleLog _log;
    private readonly RuleWatcher _watcher;
    private readonly RuleCloser _closer;
    private readonly BackgroundWatcher _background;
    private readonly LaunchGuard _guard;
    private readonly IDialogs _dialogs;
    private readonly Notice _notice;
    private readonly Func<RefusalReason, string> _reasonText;
    private readonly IUiThread _ui;
    private readonly TimeProvider _time;
    private readonly MergedRows<RuleKey, OwnRule, LimitRow> _limits;
    private readonly MergedRows<RuleTrigger, TriggerData, TriggerRow> _triggers;

    // Только для потока интерфейса
    private IReadOnlyList<RuleTrigger> _recent = [];
    private bool _isShown;
    private bool _isReading;
    private int _asked;

    public RulesViewModel(
        IRuleStore store,
        IRuleLog log,
        RuleWatcher watcher,
        RuleCloser closer,
        BackgroundWatcher background,
        LaunchGuard guard,
        IIconLoader icons,
        IDialogs dialogs,
        Notice notice,
        Func<RefusalReason, string> reasonText,
        IUiThread ui,
        TimeProvider time)
    {
        _store = store;
        _log = log;
        _watcher = watcher;
        _closer = closer;
        _background = background;
        _guard = guard;
        _reasonText = reasonText;
        _dialogs = dialogs;
        _notice = notice;
        _ui = ui;
        _time = time;
        _limits = new(rule => rule.Key, key => new LimitRow(key, Turn, React, Remove, icons));
        _triggers = new(data => data.Trigger, key => new TriggerRow(key, icons));
        Size = Sizes.Single(size => size.Value == 4 * Gigabyte);
        Share = Shares.Single(share => share.Value == 30);
        Duration = Durations.Single(duration => duration.Value == TimeSpan.FromMinutes(10));
        _watcher.Triggered += OnRecorded;
        _closer.Finished += OnRecorded;
        _background.Recorded += OnRecorded;
        _guard.Finished += OnRecorded;
    }

    public event Action<bool>? RowsChanging;

    public static string GrowthAbout { get; } = Format.Text(
        Strings.RuleGrowthAbout,
        GrowthRule.Bytes / Gigabyte,
        Format.Minutes(GrowthRule.HoldFor),
        Format.Minutes(GrowthRule.SettleTime));

    public static string BackgroundAbout { get; } = Format.Text(
        Strings.RuleBackgroundAbout, Format.Percent(BackgroundRule.BusyPercent), Format.Duration(BackgroundRule.BusyFor));

    public static string CpuAbout { get; } = Format.Text(
        Strings.RuleCpuAbout, Environment.ProcessorCount, Format.Percent(100.0 / Environment.ProcessorCount));

    public static IReadOnlyList<ValueChoice<RuleReaction>> Reactions { get; } =
    [
        new(RuleReaction.Record, Strings.ReactionRecord),
        new(RuleReaction.Warn, Strings.ReactionWarn),
        new(RuleReaction.Close, Strings.ReactionClose),
    ];

    public IReadOnlyList<ValueChoice<RuleKind>> Kinds { get; } =
        [new(RuleKind.Memory, Strings.RuleMoreThan), new(RuleKind.Cpu, Strings.RuleCpuMoreThan), new(RuleKind.Launch, Strings.RuleBanKind)];

    /// <summary>Доли всей машины. Малые нужны: программа, занявшая одно ядро из 16, это всего 6%.</summary>
    public IReadOnlyList<ValueChoice<double>> Shares { get; } =
        [.. new double[] { 5, 10, 15, 20, 30, 50, 70, 90 }.Select(percent => new ValueChoice<double>(percent, Format.Percent(percent)))];

    public IReadOnlyList<ValueChoice<long>> Sizes { get; } =
        [.. new[] { 1, 1.5, 2, 3, 4, 6, 8, 12 }.Select(count => (long)(count * Gigabyte)).Select(bytes => new ValueChoice<long>(bytes, Format.Bytes(bytes)))];

    public IReadOnlyList<ValueChoice<TimeSpan>> Durations { get; } =
        [.. new[] { 1, 5, 10, 30, 60 }.Select(count => TimeSpan.FromMinutes(count)).Select(time => new ValueChoice<TimeSpan>(time, Format.Minutes(time)))];

    public ObservableCollection<LimitRow> Limits => _limits.Rows;

    public ObservableCollection<TriggerRow> Triggers => _triggers.Rows;

    /// <summary>Готовое правило «Программа разрослась».</summary>
    [ObservableProperty]
    public partial bool IsGrowthOn { get; set; }

    /// <summary>Что делать по готовому правилу.</summary>
    [ObservableProperty]
    public partial RuleReaction GrowthReaction { get; set; }

    /// <summary>Готовое правило «Не давать фону тормозить». Само оно только записывает.</summary>
    [ObservableProperty]
    public partial bool IsBackgroundOn { get; set; }

    /// <summary>Можно ли этому правилу менять приоритеты.</summary>
    [ObservableProperty]
    public partial bool IsSlowingOn { get; set; }

    /// <summary>За чем следит правило, которое сейчас заводят.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMemory), nameof(IsCpu), nameof(IsLaunch))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial RuleKind Kind { get; set; }

    public bool IsMemory => Kind == RuleKind.Memory;

    public bool IsCpu => Kind == RuleKind.Cpu;

    public bool IsLaunch => Kind == RuleKind.Launch;

    /// <summary>Из чего выбирать: программы, которые работают сейчас, самые большие или самые занятые первыми.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ProgramChoice> Programs { get; private set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial ProgramChoice? Program { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial ValueChoice<long>? Size { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial ValueChoice<double>? Share { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial ValueChoice<TimeSpan>? Duration { get; set; }

    /// <summary>Правило такого вида у программы одно, поэтому второе заменило бы первое.</summary>
    [ObservableProperty]
    public partial string AddText { get; private set; } = Strings.RuleAdd;

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    /// <summary>Страницу открыли или закрыли. На закрытой ничего не читается.</summary>
    public void SetShown(bool isShown)
    {
        if (isShown == _isShown)
            return;

        _isShown = isShown;
        if (!isShown)
            return;

        ShowRules();
        RefreshPrograms();
        _ = ReadTriggersAsync();
    }

    /// <summary>Список программ открывают: в нём должны быть те, кто работает сейчас.</summary>
    public void RefreshPrograms()
    {
        var chosen = Program?.Program.Key;
        Programs =
        [
            .. _watcher.Programs
                .Where(program => program.Identity is not null)
                .OrderByDescending(program => IsCpu ? program.CpuPercent ?? 0 : 0)
                .ThenByDescending(program => program.PrivateBytes)
                .Select(program => new ProgramChoice(program.Identity!, Now(program), program.Identity!.Path)),
        ];
        Program = Programs.FirstOrDefault(choice => choice.Program.Key == chosen);
    }

    public void Dispose()
    {
        _watcher.Triggered -= OnRecorded;
        _closer.Finished -= OnRecorded;
        _background.Recorded -= OnRecorded;
        _guard.Finished -= OnRecorded;
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        if (this is { IsLaunch: true, Program.Program: { } banned })
        {
            await BanAsync(banned);
        }
        else if (this is { Program.Program: { } program, Duration.Value: var holdFor } && CanAdd())
        {
            // Человек правит числа, а что делать, он уже решил
            var reaction = FindRule(Program) is HeldRule rule ? rule.Reaction : RuleReaction.Record;
            Save(_store.Get().With(IsCpu
                ? new CpuRule(program, Share!.Value, holdFor, IsOn: true, reaction)
                : new LimitRule(program, Size!.Value, holdFor, IsOn: true, reaction)));
            Program = null;
        }
    }

    /// <summary>Закрывать запрет будет без предупреждения, поэтому согласие на него спрашивают сразу.</summary>
    private async Task BanAsync(UsageProgram program)
    {
        if (await Task.Run(() => _guard.FindObstacle(program)) is { } reason)
        {
            _notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.BanRefused, program.Name, _reasonText(reason)));
            return;
        }

        var question = new Question(
            Format.Text(Strings.BanTitle, program.Name), Strings.BanMessage, Strings.BanButton, IsDangerous: true, new PathLine(program.Path));
        if (!await _dialogs.ConfirmAsync(question))
            return;

        Save(_store.Get().With(new BanRule(program, IsOn: true)));
        Program = null;
    }

    private bool CanAdd() => Program is not null && Kind switch
    {
        RuleKind.Launch => true,
        RuleKind.Cpu => Share is not null && Duration is not null,
        _ => Size is not null && Duration is not null,
    };

    private string Now(WatchedProgram program) => !IsCpu ? Format.Bytes(program.PrivateBytes)
        : program.CpuPercent is { } percent ? Format.Percent(percent)
        : Strings.UnknownValue;

    private void Turn(RuleKey key, bool isOn)
    {
        var rules = _store.Get();
        if (rules.Find(key) is { } rule)
            Save(rules.With(rule with { IsOn = isOn }));
    }

    private async void React(RuleKey key, RuleReaction reaction)
    {
        if (_store.Get().Find(key) is not HeldRule asked)
            return;

        var question = new Question(
            Format.Text(Strings.AllowCloseTitle, asked.Program.Name),
            Format.Text(Strings.AllowCloseMessage, Format.Minutes(RuleCloser.Notice)),
            Strings.AllowClose,
            IsDangerous: true,
            new PathLine(asked.Program.Path));
        if (reaction == RuleReaction.Close && !await _dialogs.ConfirmAsync(question))
        {
            ShowRules();
            return;
        }

        // Пока человек думал, правило могли поменять. Разрешение он давал тому, которое видел
        var rules = _store.Get();
        if (rules.Find(key) == asked)
            Save(rules.With(asked with { Reaction = reaction }));
        else
            ShowRules();
    }

    private async void ReactToGrowth(RuleReaction reaction)
    {
        var question = new Question(
            Strings.AllowCloseAnyTitle,
            Format.Text(Strings.AllowCloseAnyMessage, Format.Minutes(RuleCloser.Notice)),
            Strings.AllowClose,
            IsDangerous: true);
        if (reaction == RuleReaction.Close && !await _dialogs.ConfirmAsync(question))
            ShowRules();
        else
            Save(_store.Get() with { OnGrowth = reaction });
    }

    private void Remove(RuleKey key) => Save(_store.Get().Without(key));

    private void Save(RuleSet rules)
    {
        if (!_store.TrySet(rules))
            _notice.Show(InfoBarSeverity.Error, Strings.RulesNotSaved);

        // Показываем то, что вышло на самом деле, а не то, что нажали
        ShowRules();
    }

    private void ShowRules()
    {
        var rules = _store.Get();
        _isReading = true;
        IsGrowthOn = rules.IsGrowthOn;
        GrowthReaction = rules.OnGrowth;
        IsBackgroundOn = rules.IsBackgroundOn;
        IsSlowingOn = rules.IsSlowingOn;
        _isReading = false;
        ShowAddText();
        _limits.Apply([.. rules.Limits, .. rules.CpuLimits, .. rules.Bans]);
    }

    private void ShowAddText() => AddText = IsLaunch ? Strings.BanAdd
        : FindRule(Program) is null ? Strings.RuleAdd
        : Strings.RuleChange;

    private OwnRule? FindRule(ProgramChoice? choice) =>
        choice is null ? null : _store.Get().Find(new RuleKey(Kind, choice.Program.Key));

    private void ShowChosenRule()
    {
        ShowAddText();
        if (FindRule(Program) is not HeldRule rule)
            return;

        // Правят то, что уже есть. Чисел из файла в списке может и не быть, тогда остаётся прежний выбор
        if (rule is LimitRule limit)
            Size = Sizes.FirstOrDefault(size => size.Value == limit.Bytes) ?? Size;
        if (rule is CpuRule cpu)
            Share = Shares.FirstOrDefault(share => share.Value == cpu.Percent) ?? Share;
        Duration = Durations.FirstOrDefault(duration => duration.Value == rule.HoldFor) ?? Duration;
    }

    private void OnRecorded(RuleTrigger trigger) => _ui.Post(() =>
    {
        if (_isShown)
            _ = ReadTriggersAsync();
    });

    private async Task ReadTriggersAsync()
    {
        var asked = ++_asked;
        var recent = await Task.Run(() => _log.ReadRecent(MaxTriggers)).ConfigureAwait(false);
        _ui.Post(() =>
        {
            // Пока читали, спросили ещё раз: тот ответ свежее
            if (asked != _asked)
                return;
            _recent = recent;
            ShowTriggers();
        });
    }

    private void ShowTriggers()
    {
        var now = ToLocal(_time.GetUtcNow().UtcDateTime);
        var found = _recent
            .Where(trigger => trigger.ProgramName.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || (trigger.ProgramPath?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false)
                || (trigger.Background?.StartedBy?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false))
            .Distinct()
            .Select(trigger => new TriggerData(trigger, Format.Moment(ToLocal(trigger.AtUtc), now)))
            .ToList();
        RowsChanging?.Invoke(true);
        _triggers.Apply(found);
        RowsChanging?.Invoke(false);
        EmptyText = found.Count > 0 ? ""
            : _recent.Count > 0 ? Format.Text(Strings.SearchEmpty, Search)
            : Strings.RulesNothingYet;
    }

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, _time.LocalTimeZone);

    partial void OnIsGrowthOnChanged(bool value)
    {
        if (!_isReading)
            Save(_store.Get() with { IsGrowthOn = value });
    }

    partial void OnIsBackgroundOnChanged(bool value)
    {
        if (!_isReading)
            Save(_store.Get() with { IsBackgroundOn = value });
    }

    partial void OnIsSlowingOnChanged(bool value)
    {
        if (!_isReading)
            Save(_store.Get() with { IsSlowingOn = value });
    }

    partial void OnGrowthReactionChanged(RuleReaction value)
    {
        if (!_isReading)
            ReactToGrowth(value);
    }

    partial void OnKindChanged(RuleKind value)
    {
        RefreshPrograms();
        ShowChosenRule();
    }

    partial void OnProgramChanged(ProgramChoice? value) => ShowChosenRule();

    partial void OnSearchChanged(string value) => ShowTriggers();
}
