using System.Windows;
using System.Windows.Controls;

namespace Vahter.App.Shell;

/// <summary>Флажки логических процессоров.</summary>
public partial class CoresView : UserControl
{
    public CoresView()
    {
        InitializeComponent();

        // В тёмной теме WPF-UI красит флажок не тем оттенком акцента, что кнопки. В контрастной теме цвета задаёт сама Windows
        if (!SystemParameters.HighContrast)
            Resources["CheckBoxCheckBackgroundFillChecked"] = Application.Current.FindResource("AccentFillColorDefaultBrush");
    }
}
