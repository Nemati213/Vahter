using Vahter.App.Resources;
using Vahter.Core.Startup;

namespace Vahter.App.Lists;

/// <param name="Entry">Запись автозагрузки.</param>
/// <param name="Load">Сколько программа занимает сейчас. null: не работает или узнать нельзя.</param>
/// <param name="IsLoadKnown">Есть ли уже кадр, по которому это видно.</param>
public sealed record StartupData(StartupEntry Entry, StartupLoad? Load, bool IsLoadKnown);

/// <summary>Запись автозагрузки. Только показывает: менять автозагрузку строка не умеет.</summary>
public sealed class StartupRow(string id, IIconLoader icons) : IconRow(icons), IListRow<string, StartupData>
{
    public string Key { get; } = id;

    public string NoteText { get; private set => SetProperty(ref field, value); } = "";

    public string StateText { get; private set => SetProperty(ref field, value); } = "";

    public string PlaceText { get; private set => SetProperty(ref field, value); } = "";

    /// <summary>Где именно лежит запись и как она там названа.</summary>
    public string PlaceTip { get; private set => SetProperty(ref field, value); } = "";

    public string CpuText { get; private set => SetProperty(ref field, value); } = "";

    public string ResidentText { get; private set => SetProperty(ref field, value); } = "";

    public string CompanyText { get; private set => SetProperty(ref field, value); } = "";

    public string CommandText { get; private set => SetProperty(ref field, value); } = "";

    public static string NameOf(StartupPlace place) => place switch
    {
        StartupPlace.UserRegistry => Strings.StartupUserRegistry,
        StartupPlace.MachineRegistry => Strings.StartupMachineRegistry,
        StartupPlace.UserFolder => Strings.StartupUserFolder,
        StartupPlace.CommonFolder => Strings.StartupCommonFolder,
        StartupPlace.StoreApp => Strings.StartupStoreApp,
        StartupPlace.Scheduler => Strings.StartupScheduler,
        StartupPlace.Policy => Strings.StartupPolicy,
        _ => throw new ArgumentOutOfRangeException(nameof(place)),
    };

    public void Update(StartupData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var entry = data.Entry;
        Path = entry.IsFileMissing ? null : entry.Path;
        NameText = entry.Name;
        NoteText = entry.IsFileMissing ? Strings.StartupNoFile : "";
        StateText = !entry.IsOn ? Strings.StartupOff : entry.IsOnce ? Strings.StartupOnce : Strings.StartupOn;
        PlaceText = NameOf(entry.Place);
        PlaceTip = entry.RawName.StartsWith('\\') ? entry.RawName : $@"{entry.Location}\{entry.RawName}";
        CompanyText = entry.Company ?? "";
        CommandText = entry.Command ?? "";
        CpuText = data.Load is { } load ? Format.Cpu(load.Total) : "";
        ResidentText = data.Load is { } size ? Format.Bytes(size.Total.WorkingSetBytes)
            : !data.IsLoadKnown || entry.ProgramKeys.Count == 0 ? Strings.UnknownValue
            : Strings.StartupNotRunning;
        SpokenName = string.Join(", ", new[] { entry.Name, StateText, NoteText }.Where(text => text.Length > 0));
        RefreshIcon();
    }
}
