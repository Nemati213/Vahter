using Vahter.App.Resources;
using Vahter.Core.History;
using Vahter.Core.Programs;

namespace Vahter.App.Lists;

/// <param name="IsFocusKnown">Известно ли хоть что-то об активном окне за это время.</param>
/// <param name="Longest">Самое долгое известное время за период: столько занимает полная полоса.</param>
public sealed record UsageData(UsageRow Usage, bool IsFocusKnown, TimeSpan Longest);

/// <summary>Программа за день или неделю: сколько была запущена и сколько её окно было активным.</summary>
public sealed class UsageListRow(string key, IIconLoader icons) : IconRow(icons), IListRow<string, UsageData>
{
    /// <summary>Ширина полной полосы.</summary>
    public const double BarWidth = 140;

    public string Key { get; } = key;

    public string RunningText { get; private set => SetProperty(ref field, value); } = "";

    public string ActiveText { get; private set => SetProperty(ref field, value); } = "";

    public double RunningWidth { get; private set => SetProperty(ref field, value); }

    public double ActiveWidth { get; private set => SetProperty(ref field, value); }

    /// <summary>Под одним python.exe прячутся разные программы, и это не видно по имени.</summary>
    public string NoteText { get; private set => SetProperty(ref field, value); } = "";

    public string PathText { get; private set => SetProperty(ref field, value); } = "";

    public void Update(UsageData data)
    {
        var (program, running, active, _) = data.Usage;
        Path = program.Path;
        PathText = program.Path;
        NameText = program.Name;
        NoteText = ProgramAggregator.IsShellOrRuntime(program.Name) ? Strings.UsageManyInside : "";
        SpokenName = NoteText.Length == 0 ? program.Name : $"{program.Name}, {NoteText}";
        RunningText = Format.Minutes(running);
        ActiveText = data.IsFocusKnown ? Format.Minutes(active) : Strings.UsageUnknown;
        RunningWidth = WidthOf(running, data.Longest);
        ActiveWidth = WidthOf(active, data.Longest);
        RefreshIcon();
    }

    private static double WidthOf(TimeSpan time, TimeSpan longest) =>
        longest <= TimeSpan.Zero ? 0 : Math.Round(time / longest * BarWidth, 1);
}
