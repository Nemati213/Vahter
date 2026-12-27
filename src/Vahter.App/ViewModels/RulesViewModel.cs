using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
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
    private readonly IDialogs _dialogs;
    private readonly Notice _notice;
    private readonly IUiThread _ui;
    private readonly TimeProvider _time;
    private readonly MergedRows<string, LimitRule, LimitRow> _limits;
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
        IIconLoader icons,
        IDialogs dialogs,
        Notice notice,
        IUiThread ui,
        TimeProvider time)
    {
        _store = store;
        _log = log;
        _watcher = watcher;
        _closer = closer;
        _background = background;
        _dialogs = dialogs;
        _notice = notice;
        _ui = ui;
        _time = time;
        _limits = new(rule => rule.Program.Key, key => new LimitRow(key, Turn, React, Remove, icons));
        _triggers = new(data => data.Trigger, key => new TriggerRow(key, icons));
        Size = Sizes.Single(size => size.Value == 4 * Gigabyte);
        Duration = Durations.Single(duration => duration.Value == TimeSpan.FromMinutes(10));
        _watcher.Triggered += OnRecorded;
        _closer.Finished += OnRecorded;
        _background.Recorded += OnRecorded;
    }

    public event Action<bool>? RowsChanging;

    public static string GrowthAbout { get; } = Format.Text(
        Strings.RuleGrowthAbout,
        GrowthRule.Bytes / Gigabyte,
        Format.Minutes(GrowthRule.HoldFor),
        Format.Minutes(GrowthRule.SettleTime));

    public static string BackgroundAbout { get; } = Format.Text(
        Strings.RuleBackgroundAbout, Format.Percent(BackgroundRule.BusyPercent), Format.Duration(BackgroundRule.BusyFor));

    public static IReadOnlyList<ValueChoice<RuleReaction>> Reactions { get; } =
    [
        new(RuleReaction.Record, Strings.ReactionRecord),
        new(RuleReaction.Warn, Strings.ReactionWarn),
        new(RuleReaction.Close, Strings.ReactionClose),
    ];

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

    /// <summary>Проба готового правила «Не давать фону тормозить».</summary>
    [ObservableProperty]
    public partial bool IsBackgroundOn { get; set; }

    /// <summary>Из чего выбирать: программы, которые работают сейчас, самые большие первыми.</summary>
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
    public partial ValueChoice<TimeSpan>? Duration { get; set; }

    /// <summary>Правило у программы одно, поэтому второе заменило бы первое.</summary>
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
                .OrderByDescending(program => program.PrivateBytes)
                .Select(program => new ProgramChoice(program.Identity!, Format.Bytes(program.PrivateBytes), program.Identity!.Path)),
        ];
        Program = Programs.FirstOrDefault(choice => choice.Program.Key == chosen);
    }

    public void Dispose()
    {
        _watcher.Triggered -= OnRecorded;
        _closer.Finished -= OnRecorded;
        _background.Recorded -= OnRecorded;
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        if (this is { Program: { } program, Size: { } size, Duration: { } duration })
        {
            // Человек правит числа, а что делать, он уже решил
            var reaction = FindRule(program)?.Reaction ?? RuleReaction.Record;
            Save(_store.Get().With(new LimitRule(program.Program, size.Value, duration.Value, IsOn: true, reaction)));
            Program = null;
        }
    }

    private bool CanAdd() => this is { Program: not null, Size: not null, Duration: not null };

    private void Turn(string key, bool isOn)
    {
        var rules = _store.Get();
        if (rules.Limits.FirstOrDefault(rule => rule.Program.Key == key) is { } rule)
            Save(rules.With(rule with { IsOn = isOn }));
    }

    private async void React(string key, RuleReaction reaction)
    {
        if (_store.Get().Limits.FirstOrDefault(rule => rule.Program.Key == key) is not { } asked)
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
        if (rules.Limits.Contains(asked))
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

    private void Remove(string key) => Save(_store.Get().Without(key));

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
        _isReading = false;
        _limits.Apply(rules.Limits);
        AddText = FindRule(Program) is null ? Strings.RuleAdd : Strings.RuleChange;
    }

    private LimitRule? FindRule(ProgramChoice? choice) =>
        choice is null ? null : _store.Get().Limits.FirstOrDefault(rule => rule.Program.Key == choice.Program.Key);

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

    partial void OnGrowthReactionChanged(RuleReaction value)
    {
        if (!_isReading)
            ReactToGrowth(value);
    }

    partial void OnProgramChanged(ProgramChoice? value)
    {
        var rule = FindRule(value);
        AddText = rule is null ? Strings.RuleAdd : Strings.RuleChange;
        if (rule is null)
            return;

        // Правят то, что уже есть. Чисел из файла в списке может и не быть, тогда остаётся прежний выбор
        Size = Sizes.FirstOrDefault(size => size.Value == rule.Bytes) ?? Size;
        Duration = Durations.FirstOrDefault(duration => duration.Value == rule.HoldFor) ?? Duration;
    }

    partial void OnSearchChanged(string value) => ShowTriggers();
}
