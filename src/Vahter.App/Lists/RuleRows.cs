using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.Core.History;
using Vahter.Core.Rules;

namespace Vahter.App.Lists;

/// <summary>Правила словами.</summary>
internal static class RuleTexts
{
    /// <summary>Что случилось: одинаково в списке, в уведомлении и в окне отмены.</summary>
    public static string Of(RuleTrigger trigger) => trigger.LimitBytes is { } limit
        ? Limit(limit, trigger.HeldFor)
        : Format.Text(Strings.RuleGrown, Format.Bytes(trigger.GrowthBytes));

    public static string Limit(long bytes, TimeSpan holdFor) =>
        Format.Text(Strings.RuleLimit, Format.Bytes(bytes), Format.Minutes(holdFor));

    /// <summary>Как правило названо в журнале действий.</summary>
    public static string NameOf(LimitRule? limit) => limit is null
        ? Strings.RuleGrowth
        : Format.Text(Strings.RuleName, limit.Program.Name, Limit(limit.Bytes, limit.HoldFor));
}

/// <summary>Своё правило в списке. Флажок и кнопка просят об изменении, а строку меняет уже сохранённое правило.</summary>
public sealed class LimitRow : IconRow, IListRow<string, LimitRule>
{
    private readonly Action<string, bool> _turn;
    private readonly Action<string, RuleReaction> _react;
    private bool _isOn;
    private RuleReaction _reaction;

    /// <param name="key">Ключ программы: правило у неё одно.</param>
    /// <param name="turn">Человек щёлкнул флажок.</param>
    /// <param name="react">Человек выбрал, что делать.</param>
    /// <param name="remove">Человек убирает правило.</param>
    /// <param name="icons">Значки.</param>
    public LimitRow(
        string key, Action<string, bool> turn, Action<string, RuleReaction> react, Action<string> remove, IIconLoader icons)
        : base(icons)
    {
        Key = key;
        _turn = turn;
        _react = react;
        RemoveCommand = new RelayCommand(() => remove(key));
    }

    public string Key { get; }

    public IRelayCommand RemoveCommand { get; }

    public string RuleText { get; private set => SetProperty(ref field, value); } = "";

    public string ReactionName { get; private set => SetProperty(ref field, value); } = "";

    public string RemoveText { get; private set => SetProperty(ref field, value); } = "";

    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (value != _isOn)
                _turn(Key, value);
        }
    }

    public RuleReaction Reaction
    {
        get => _reaction;
        set
        {
            if (value != _reaction)
                _react(Key, value);
        }
    }

    public void Update(LimitRule data)
    {
        Path = data.Program.Path;
        NameText = data.Program.Name;
        RuleText = RuleTexts.Limit(data.Bytes, data.HoldFor);
        SpokenName = $"{NameText}, {RuleText}";
        RemoveText = Format.Text(Strings.RuleRemove, NameText);
        ReactionName = Format.Text(Strings.RuleReactionOf, NameText);
        _isOn = data.IsOn;
        _reaction = data.Reaction;

        // Всегда: если записать не вышло или человек передумал, на экране надо вернуть прежнее
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Reaction));
        RefreshIcon();
    }
}

/// <param name="Trigger">Что записано.</param>
/// <param name="WhenText">Когда, по местному времени.</param>
public sealed record TriggerData(RuleTrigger Trigger, string WhenText);

/// <summary>Одна запись: правило сработало или довело дело до конца.</summary>
public sealed class TriggerRow(RuleTrigger key, IIconLoader icons) : IconRow(icons), IListRow<RuleTrigger, TriggerData>
{
    public RuleTrigger Key { get; } = key;

    public string WhenText { get; private set => SetProperty(ref field, value); } = "";

    public string RuleText { get; private set => SetProperty(ref field, value); } = "";

    public string DoneText { get; private set => SetProperty(ref field, value); } = "";

    public string CommittedText { get; private set => SetProperty(ref field, value); } = "";

    public string ResidentText { get; private set => SetProperty(ref field, value); } = "";

    public string CloseText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(TriggerData data)
    {
        var trigger = data.Trigger;
        Path = trigger.ProgramPath;
        PathText = trigger.ProgramPath ?? Strings.PathUnknown;
        NameText = trigger.ProgramName;
        WhenText = data.WhenText;
        RuleText = RuleTexts.Of(trigger);
        DoneText = trigger.Step switch
        {
            RuleStep.Closed => Strings.DoneClosed,
            RuleStep.PartlyClosed => Strings.DonePartly,
            RuleStep.NotClosed => Strings.DoneFailed,
            RuleStep.Cancelled => Strings.DoneCancelled,
            _ => trigger.Reaction switch
            {
                RuleReaction.Warn => Strings.DoneWarned,
                RuleReaction.Close => Strings.DoneWaiting,
                _ => Strings.DoneRecorded,
            },
        };
        CommittedText = Format.Bytes(trigger.PrivateBytes);
        ResidentText = Format.Bytes(trigger.WorkingSetBytes);
        CloseText = trigger.Step != RuleStep.Triggered ? "" : trigger.Close switch
        {
            CloseForecast.WouldClose => Strings.CloseYes,
            CloseForecast.EnoughMemory => Strings.CloseEnoughMemory,
            CloseForecast.NobodyWatching => Strings.CloseNobodyWatching,
            CloseForecast.InUse => Strings.CloseInUse,
            CloseForecast.FocusUnknown => Strings.CloseFocusUnknown,
            CloseForecast.ManyInside => Strings.CloseManyInside,
            _ => Strings.CloseProtected,
        };
        SpokenName = $"{WhenText}, {NameText}, {RuleText}, {DoneText}";
        RefreshIcon();
    }
}

/// <summary>Программа, для которой можно завести своё правило.</summary>
/// <param name="Program">Программа.</param>
/// <param name="SizeText">Сколько у неё выделено сейчас.</param>
/// <param name="PathText">По одному имени разные программы не отличить.</param>
public sealed record ProgramChoice(UsageProgram Program, string SizeText, string PathText)
{
    /// <summary>Это читает диктор.</summary>
    public override string ToString() => $"{Program.Name}, {SizeText}, {PathText}";
}

/// <summary>Готовое значение в выпадающем списке: ошибиться при вводе нельзя.</summary>
public sealed record ValueChoice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
