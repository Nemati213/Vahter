using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Memory;
using Wpf.Ui.Controls;

namespace Vahter.App.ViewModels;

/// <summary>Полоса памяти внизу и предупреждение о нехватке.</summary>
public sealed partial class MemoryViewModel : ObservableObject
{
    private PressureLevel _level;

    [ObservableProperty]
    public partial string PhysicalText { get; private set; } = "";

    [ObservableProperty]
    public partial double PhysicalPercent { get; private set; }

    [ObservableProperty]
    public partial string CommitText { get; private set; } = "";

    [ObservableProperty]
    public partial double CommitPercent { get; private set; }

    public Notice Warning { get; } = new();

    public string? CulpritId { get; private set; }

    public void Update(MemoryStatus memory, MemoryPressure pressure)
    {
        var used = memory.TotalPhysical - memory.AvailablePhysical;
        PhysicalText = Format.Text(Strings.MemoryUsed, Format.Bytes(used), Format.Bytes(memory.TotalPhysical));
        PhysicalPercent = Percent(used, memory.TotalPhysical);
        CommitText = Format.Text(Strings.MemoryUsed, Format.Bytes(memory.CommitTotal), Format.Bytes(memory.CommitLimit));
        CommitPercent = Percent(memory.CommitTotal, memory.CommitLimit);

        var previous = _level;
        _level = pressure.Level;
        if (pressure.Level == PressureLevel.Normal)
        {
            Warning.IsOpen = false;
            return;
        }

        CulpritId = pressure.Culprits.Count > 0 ? pressure.Culprits[0].Program.Id : null;

        // Закрытое человеком предупреждение возвращается, только если стало хуже
        if (!Warning.IsOpen && pressure.Level <= previous)
            return;

        var culprits = string.Join(", ", pressure.Culprits.Take(3)
            .Select(culprit => Format.Text(Strings.NameWithCount, culprit.Program.ImageName, Format.Bytes(culprit.Bytes))));
        var text = pressure.Shortage.HasFlag(MemoryShortage.Commit)
            ? Format.Text(Strings.PressureCommit, Format.Bytes(memory.CommitAvailable), culprits)
            : Format.Text(Strings.PressurePhysical, Format.Bytes(memory.AvailablePhysical), culprits);
        Warning.Show(pressure.Level == PressureLevel.Critical ? InfoBarSeverity.Error : InfoBarSeverity.Warning, text);
    }

    private static double Percent(long used, long total) => total > 0 ? Math.Round(100.0 * used / total) : 0;
}
