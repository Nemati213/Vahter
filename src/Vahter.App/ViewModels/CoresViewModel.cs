using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.Core.Actions;

namespace Vahter.App.ViewModels;

/// <summary>Один логический процессор. Номер тот же, что в «Диспетчере задач»: с нуля.</summary>
public sealed partial class CoreChoice(int number, bool isSelected) : ObservableObject
{
    public ulong Bit { get; } = 1UL << number;

    public string Text { get; } = Format.Text(Strings.CoreNumber, number);

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;
}

/// <summary>На каких логических процессорах можно работать процессу.</summary>
public sealed partial class CoresViewModel : ObservableObject
{
    private const int MaskBits = 64;

    public CoresViewModel(string processName, AffinityInfo current)
    {
        Title = Format.Text(Strings.CoresTitle, processName);
        Cores = [.. Enumerable.Range(0, MaskBits)
            .Where(number => (current.SystemMask >> number & 1) != 0)
            .Select(number => new CoreChoice(number, (current.ProcessMask >> number & 1) != 0))];
        foreach (var core in Cores)
            core.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    public string Title { get; }

    public IReadOnlyList<CoreChoice> Cores { get; }

    public ulong Mask => Cores.Aggregate(0UL, (mask, core) => core.IsSelected ? mask | core.Bit : mask);

    /// <summary>Совсем без ядер процесс работать не может.</summary>
    public bool CanApply => Mask != 0;

    /// <summary>null, если отмечены не все.</summary>
    public bool? AreAllSelected => Selected == Cores.Count ? true : Selected == 0 ? false : null;

    public string CountText => Format.Text(CanApply ? Strings.CoresCount : Strings.CoresNone, Selected, Cores.Count);

    private int Selected => BitOperations.PopCount(Mask);

    /// <summary>Отмечены не все: отметить все. Отмечены все: снять.</summary>
    [RelayCommand]
    private void ToggleAll()
    {
        var select = AreAllSelected != true;
        foreach (var core in Cores)
            core.IsSelected = select;

        // Флажок уже перерисовал себя по щелчку сам, и без этого остался бы с чужим значением
        OnPropertyChanged(nameof(AreAllSelected));
    }
}
