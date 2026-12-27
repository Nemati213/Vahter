using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Rules;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Правила про память и то, что они сделали бы. Пока все правила пробные: ничего, кроме записи, не происходит.</summary>
public sealed partial class RulesViewModel : ObservableObject, IRowsPage, IDisposable
{
    private const int MaxTriggers = 200;
    private const long Gigabyte = 1L << 30;

    private readonly IRuleStore _store;
    private readonly IRuleLog _log;
    private readonly RuleTrial _trial;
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
        IRuleStore store, IRuleLog log, RuleTrial trial, IIconLoader icons, Notice notice, IUiThread ui, TimeProvider time)
    {
        _store = store;
        _log = log;
        _trial = trial;
        _notice = notice;
        _ui = ui;
        _time = time;
        _limits = new(rule => rule.Program.Key, key => new LimitRow(key, Turn, Remove, icons));
        _triggers = new(data => data.Trigger, key => new TriggerRow(key, icons));
        Size = Sizes.Single(size => size.Value == 4 * Gigabyte);
        Duration = Durations.Single(duration => duration.Value == TimeSpan.FromMinutes(10));
        _trial.Triggered += OnTriggered;
    }

    public event Action<bool>? RowsChanging;

    public static string GrowthAbout { get; } = Format.Text(
        Strings.RuleGrowthAbout,
        GrowthRule.Bytes / Gigabyte,
        Format.Minutes(GrowthRule.HoldFor),
        Format.Minutes(GrowthRule.SettleTime));

    public IReadOnlyList<ValueChoice<long>> Sizes { get; } =
        [.. new[] { 1, 1.5, 2, 3, 4, 6, 8, 12 }.Select(count => (long)(count * Gigabyte)).Select(bytes => new ValueChoice<long>(bytes, Format.Bytes(bytes)))];

    public IReadOnlyList<ValueChoice<TimeSpan>> Durations { get; } =
        [.. new[] { 1, 5, 10, 30, 60 }.Select(count => TimeSpan.FromMinutes(count)).Select(time => new ValueChoice<TimeSpan>(time, Format.Minutes(time)))];

    public ObservableCollection<LimitRow> Limits => _limits.Rows;

    public ObservableCollection<TriggerRow> Triggers => _triggers.Rows;

    /// <summary>Готовое правило «Программа разрослась».</summary>
    [ObservableProperty]
    public partial bool IsGrowthOn { get; set; }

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
            .. _trial.Programs
                .Where(program => program.Identity is not null)
                .OrderByDescending(program => program.PrivateBytes)
                .Select(program => new ProgramChoice(program.Identity!, Format.Bytes(program.PrivateBytes), program.Identity!.Path)),
        ];
        Program = Programs.FirstOrDefault(choice => choice.Program.Key == chosen);
    }

    public void Dispose() => _trial.Triggered -= OnTriggered;

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        if (this is { Program: { } program, Size: { } size, Duration: { } duration })
        {
            Save(_store.Get().With(new LimitRule(program.Program, size.Value, duration.Value, IsOn: true)));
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
        _isReading = false;
        _limits.Apply(rules.Limits);
        AddText = FindRule(Program) is null ? Strings.RuleAdd : Strings.RuleChange;
    }

    private LimitRule? FindRule(ProgramChoice? choice) =>
        choice is null ? null : _store.Get().Limits.FirstOrDefault(rule => rule.Program.Key == choice.Program.Key);

    private void OnTriggered() => _ui.Post(() =>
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
                || (trigger.ProgramPath?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false))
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
