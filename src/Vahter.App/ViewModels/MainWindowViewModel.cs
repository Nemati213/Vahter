using CommunityToolkit.Mvvm.ComponentModel;
using Vahter.App.Resources;

namespace Vahter.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string StatusText { get; set; } = Strings.ProcessListPending;
}
