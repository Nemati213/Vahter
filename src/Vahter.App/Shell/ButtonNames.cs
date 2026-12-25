using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Vahter.App.Resources;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Имена для диктора у кнопок, которые нарисованы внутри WPF-UI: сами они молчат.</summary>
internal static class ButtonNames
{
    /// <summary>Повторять, когда окно развернули или вернули: у средней кнопки меняется смысл.</summary>
    public static void Apply(Window window)
    {
        foreach (var element in Descendants(window))
        {
            switch (element)
            {
                case TitleBarButton button when NameOf(button.ButtonType, window.WindowState) is { } name:
                    AutomationProperties.SetName(button, name);
                    break;
                case InfoBar bar:
                    // Закрытая полоса ещё не построена, а имя кнопке нужно к первому показу
                    bar.ApplyTemplate();
                    if (bar.Template?.FindName("CloseButton", bar) is DependencyObject close)
                        AutomationProperties.SetName(close, Strings.CloseNotice);
                    break;
            }
        }
    }

    private static string? NameOf(TitleBarButtonType type, WindowState state) => type switch
    {
        TitleBarButtonType.Minimize => Strings.WindowMinimize,
        TitleBarButtonType.Maximize or TitleBarButtonType.Restore =>
            state == WindowState.Maximized ? Strings.WindowRestore : Strings.WindowMaximize,
        TitleBarButtonType.Close => Strings.WindowClose,
        _ => null,
    };

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var next in Descendants(child))
                yield return next;
        }
    }
}
