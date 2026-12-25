using System.Windows;
using System.Windows.Controls;
using Vahter.App.Resources;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Vahter.App.Shell;

/// <param name="IsDangerous">Случайный Enter должен отменять, а не соглашаться.</param>
public sealed record Question(
    string Title,
    string Message,
    string ConfirmText,
    bool IsDangerous,
    IReadOnlyList<string>? Details = null);

public interface IDialogs
{
    Task<bool> ConfirmAsync(Question question);
}

/// <summary>Диалоги внутри окна, как в «Параметрах».</summary>
public sealed class ContentDialogs : IDialogs
{
    public ContentDialogHost? Host { get; set; }

    public async Task<bool> ConfirmAsync(Question question)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = question.Message, TextWrapping = TextWrapping.Wrap });
        if (question.Details is { Count: > 0 })
        {
            content.Children.Add(new ScrollViewer
            {
                MaxHeight = 220,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new ItemsControl { ItemsSource = question.Details },
            });
        }

        var dialog = new ContentDialog(Host)
        {
            Title = question.Title,
            Content = content,
            PrimaryButtonText = question.ConfirmText,
            CloseButtonText = Strings.Cancel,
            DefaultButton = question.IsDangerous ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
