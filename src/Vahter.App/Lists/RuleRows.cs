using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.Core.History;
using Vahter.Core.Rules;

namespace Vahter.App.Lists;

/// <summary>Своё правило в списке. Флажок и кнопка просят об изменении, а строку меняет уже сохранённое правило.</summary>
public sealed class LimitRow : IconRow, IListRow<string, LimitRule>
{
    private readonly Action<string, bool> _turn;
    private bool _isOn;

    /// <param name="key">Ключ программы: правило у неё одно.</param>
    /// <param name="turn">Человек щёлкнул флажок.</param>
    /// <param name="remove">Человек убирает правило.</param>
    /// <param name="icons">Значки.</param>
    public LimitRow(string key, Action<string, bool> turn, Action<string> remove, IIconLoader icons)
        : base(icons)
    {
        Key = key;
        _turn = turn;
        RemoveCommand = new RelayCommand(() => remove(key));
    }

    public string Key { get; }

    public IRelayCommand RemoveCommand { get; }

    public string RuleText { get; private set => SetProperty(ref field, value); } = "";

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

    public void Update(LimitRule data)
    {
        Path = data.Program.Path;
        NameText = data.Program.Name;
        RuleText = Format.Text(Strings.RuleLimit, Format.Bytes(data.Bytes), Format.Minutes(data.HoldFor));
        SpokenName = $"{NameText}, {RuleText}";
        RemoveText = Format.Text(Strings.RuleRemove, NameText);
        _isOn = data.IsOn;

        // Всегда: если записать не вышло, флажок на экране надо вернуть назад
        OnPropertyChanged(nameof(IsOn));
        RefreshIcon();
    }
}

/// <param name="Trigger">Что записано.</param>
/// <param name="WhenText">Когда, по местному времени.</param>
public sealed record TriggerData(RuleTrigger Trigger, string WhenText);

/// <summary>Одно срабатывание в пробном режиме.</summary>
public sealed class TriggerRow(RuleTrigger key, IIconLoader icons) : IconRow(icons), IListRow<RuleTrigger, TriggerData>
{
    public RuleTrigger Key { get; } = key;

    public string WhenText { get; private set => SetProperty(ref field, value); } = "";

    public string RuleText { get; private set => SetProperty(ref field, value); } = "";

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
        RuleText = trigger.LimitBytes is { } limit
            ? Format.Text(Strings.RuleLimit, Format.Bytes(limit), Format.Minutes(trigger.HeldFor))
            : Format.Text(Strings.RuleGrown, Format.Bytes(trigger.GrowthBytes));
        CommittedText = Format.Bytes(trigger.PrivateBytes);
        ResidentText = Format.Bytes(trigger.WorkingSetBytes);
        CloseText = trigger.Close switch
        {
            CloseForecast.WouldClose => Strings.CloseYes,
            CloseForecast.EnoughMemory => Strings.CloseEnoughMemory,
            CloseForecast.InUse => Strings.CloseInUse,
            CloseForecast.FocusUnknown => Strings.CloseFocusUnknown,
            CloseForecast.ManyInside => Strings.CloseManyInside,
            _ => Strings.CloseProtected,
        };
        SpokenName = $"{WhenText}, {NameText}, {RuleText}";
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
