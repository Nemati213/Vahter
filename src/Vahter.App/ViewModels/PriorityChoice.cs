using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.Core.Actions;

namespace Vahter.App.ViewModels;

/// <summary>Строка меню «Приоритет».</summary>
public sealed partial class PriorityChoice(ProcessPriority priority, string text, IRelayCommand select) : ObservableObject
{
    public ProcessPriority Priority { get; } = priority;

    public string Text { get; } = text;

    public IRelayCommand Select { get; } = select;

    /// <summary>Такой приоритет у процесса сейчас.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpokenText))]
    public partial bool IsCurrent { get; set; }

    /// <summary>Для диктора: точку слева он не видит.</summary>
    public string SpokenText => IsCurrent ? Format.Text(Strings.PriorityCurrent, Text) : Text;
}
