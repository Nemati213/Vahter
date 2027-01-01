using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.App.ViewModels;
using Vahter.Core.History;
using Vahter.Core.Rules;

namespace Vahter.App.Lists;

/// <summary>Правила словами.</summary>
internal static class RuleTexts
{
    /// <summary>Что случилось: одинаково в списке, в уведомлении и в окне отмены.</summary>
    public static string Of(RuleTrigger trigger) => trigger switch
    {
        { Background: { } note } => Format.Text(Strings.RuleBusy, Whole(note.TotalCpuPercent), Whole(note.CpuPercent)),
        { Launch: not null } => Strings.RuleBan,
        { Cpu: { } note } => Format.Text(Strings.RuleCpuHeld, Whole(note.AveragePercent), Format.Minutes(trigger.HeldFor)),
        { LimitBytes: { } limit } => Limit(limit, trigger.HeldFor),
        _ => Format.Text(Strings.RuleGrown, Format.Bytes(trigger.GrowthBytes)),
    };

    public static string Limit(long bytes, TimeSpan holdFor) =>
        Format.Text(Strings.RuleLimit, Format.Bytes(bytes), Format.Minutes(holdFor));

    public static string Cpu(double percent, TimeSpan holdFor) =>
        Format.Text(Strings.RuleCpuLimit, Format.Percent(percent), Format.Minutes(holdFor));

    public static string Of(OwnRule rule) => rule switch
    {
        LimitRule limit => Limit(limit.Bytes, limit.HoldFor),
        CpuRule cpu => Cpu(cpu.Percent, cpu.HoldFor),
        BanRule => Strings.RuleBan,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    /// <summary>О ком запись. Сборка узнаётся не по своему имени, а по тому, кто её запустил.</summary>
    public static string Who(RuleTrigger trigger) => (trigger.Background?.StartedBy ?? trigger.Launch?.StartedBy) is { } program
        ? Format.Text(Strings.JobOfProgram, trigger.ProgramName, program)
        : trigger.ProgramName;

    /// <summary>Что Vahter сделал.</summary>
    public static string Done(RuleTrigger trigger) => trigger switch
    {
        { Background: { End: SlowEnd.Exited } note } => Format.Text(Strings.DoneWouldEnd, Format.Duration(note.Lasted)),
        { Background: { End: not null, Result: SlowResult.Slowed } note } => Format.Text(Strings.DoneReturned, Format.Duration(note.Lasted)),
        { Background: { End: not null } note } => Format.Text(Strings.DoneWouldReturn, Format.Duration(note.Lasted)),
        { Background.Result: SlowResult.Slowed } => Strings.DoneSlowed,
        { Background.Result: SlowResult.Failed } => Strings.DoneNotSlowed,
        { Step: RuleStep.Closed } => Strings.DoneClosed,
        { Step: RuleStep.PartlyClosed } => Strings.DonePartly,
        { Step: RuleStep.NotClosed } => Strings.DoneFailed,
        { Step: RuleStep.Cancelled } => Strings.DoneCancelled,
        { Reaction: RuleReaction.Warn } => Strings.DoneWarned,
        { Reaction: RuleReaction.Close } => Strings.DoneWaiting,
        _ => Strings.DoneRecorded,
    };

    /// <summary>
    /// Можно ли было вмешаться, а в записи о конце: почему пора вернуть как было. Правило про процессор вмешиваться не умеет,
    /// и отвечать за него нечего.
    /// </summary>
    public static string May(RuleTrigger trigger) => trigger switch
    {
        { Cpu: not null } => "",
        { Background.End: { } end } => end switch
        {
            SlowEnd.CalmedDown => Strings.EndCalmedDown,
            SlowEnd.Opened => Strings.EndOpened,
            SlowEnd.NobodyAtScreen => Strings.EndNobodyAtScreen,
            SlowEnd.Sound => Strings.EndSound,
            SlowEnd.Exited => Strings.EndExited,
            SlowEnd.SwitchedOff => Strings.EndSwitchedOff,
            SlowEnd.VahterClosed => Strings.EndVahterClosed,
            _ => Strings.EndSlept,
        },
        { Background.Slow: var slow } => slow switch
        {
            SlowForecast.WouldSlow => Strings.SlowYes,
            SlowForecast.OwnPriority => Strings.SlowOwnPriority,
            SlowForecast.NobodyAtScreen => Strings.CloseNobodyWatching,
            SlowForecast.FocusUnknown => Strings.CloseFocusUnknown,
            SlowForecast.InUse => Strings.CloseInUse,
            SlowForecast.Sound => Strings.SlowSound,
            SlowForecast.SoundUnknown => Strings.SlowSoundUnknown,
            _ => Strings.SlowProtected,
        },
        { Step: not RuleStep.Triggered } => "",
        _ => trigger.Close switch
        {
            CloseForecast.WouldClose => Strings.CloseYes,
            CloseForecast.EnoughMemory => Strings.CloseEnoughMemory,
            CloseForecast.NobodyWatching => Strings.CloseNobodyWatching,
            CloseForecast.InUse => Strings.CloseInUse,
            CloseForecast.FocusUnknown => Strings.CloseFocusUnknown,
            CloseForecast.ManyInside => Strings.CloseManyInside,
            _ => Strings.CloseProtected,
        },
    };

    /// <summary>Как правило названо в журнале действий.</summary>
    public static string NameOf(LimitRule? limit) => limit is null
        ? Strings.RuleGrowth
        : Format.Text(Strings.RuleName, limit.Program.Name, Limit(limit.Bytes, limit.HoldFor));

    /// <summary>Так в журнале названо то, что Vahter переключил сам: новый процесс программы или вернувшийся к обычному режиму.</summary>
    public static string NameOf(EcoProgram program) => Format.Text(Strings.RuleEco, program.Name);

    public static string NameOf(BanRule ban) => Format.Text(Strings.RuleBanName, ban.Program.Name);

    private static string Whole(double percent) => Format.Percent(Math.Round(percent));
}

/// <summary>Своё правило в списке. Флажок и кнопка просят об изменении, а строку меняет уже сохранённое правило.</summary>
public sealed class LimitRow : IconRow, IListRow<RuleKey, OwnRule>
{
    private static readonly IReadOnlyList<ValueChoice<RuleReaction>> WithoutClosing =
        [.. RulesViewModel.Reactions.Where(choice => choice.Value != RuleReaction.Close)];

    private readonly Action<RuleKey, bool> _turn;
    private readonly Action<RuleKey, RuleReaction> _react;
    private bool _isOn;
    private RuleReaction _reaction;

    /// <param name="key">Ключ правила.</param>
    /// <param name="turn">Человек щёлкнул флажок.</param>
    /// <param name="react">Человек выбрал, что делать.</param>
    /// <param name="remove">Человек убирает правило.</param>
    /// <param name="icons">Значки.</param>
    public LimitRow(
        RuleKey key, Action<RuleKey, bool> turn, Action<RuleKey, RuleReaction> react, Action<RuleKey> remove, IIconLoader icons)
        : base(icons)
    {
        Key = key;
        _turn = turn;
        _react = react;
        RemoveCommand = new RelayCommand(() => remove(key));
    }

    public RuleKey Key { get; }

    /// <summary>Правило про процессор закрывать не умеет.</summary>
    public IReadOnlyList<ValueChoice<RuleReaction>> Reactions => Key.Kind == RuleKind.Cpu ? WithoutClosing : RulesViewModel.Reactions;

    /// <summary>Запрету запуска выбирать не из чего: он всегда закрывает.</summary>
    public bool HasReaction => Key.Kind != RuleKind.Launch;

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

    public void Update(OwnRule data)
    {
        Path = data.Program.Path;
        NameText = data.Program.Name;
        RuleText = RuleTexts.Of(data);
        SpokenName = $"{NameText}, {RuleText}";

        // У программы бывает и второе правило, поэтому одного имени диктору мало
        RemoveText = Format.Text(Strings.RuleRemove, SpokenName);
        ReactionName = Format.Text(Strings.RuleReactionOf, SpokenName);
        _isOn = data.IsOn;
        _reaction = data is HeldRule held ? held.Reaction : RuleReaction.Close;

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

    public string MayText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(TriggerData data)
    {
        var trigger = data.Trigger;
        Path = trigger.ProgramPath;
        PathText = trigger.ProgramPath ?? Strings.PathUnknown;
        NameText = RuleTexts.Who(trigger);
        WhenText = data.WhenText;
        RuleText = RuleTexts.Of(trigger);
        DoneText = RuleTexts.Done(trigger);
        CommittedText = Format.Bytes(trigger.PrivateBytes);
        ResidentText = Format.Bytes(trigger.WorkingSetBytes);
        MayText = RuleTexts.May(trigger);
        SpokenName = $"{WhenText}, {NameText}, {RuleText}, {DoneText}";
        RefreshIcon();
    }
}

/// <summary>Программа, для которой можно завести своё правило.</summary>
/// <param name="Program">Программа.</param>
/// <param name="NowText">Сколько памяти у неё выделено или сколько процессора она занимает сейчас.</param>
/// <param name="PathText">По одному имени разные программы не отличить.</param>
public sealed record ProgramChoice(UsageProgram Program, string NowText, string PathText)
{
    /// <summary>Это читает диктор.</summary>
    public override string ToString() => $"{Program.Name}, {NowText}, {PathText}";
}

/// <summary>Готовое значение в выпадающем списке: ошибиться при вводе нельзя.</summary>
public sealed record ValueChoice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
