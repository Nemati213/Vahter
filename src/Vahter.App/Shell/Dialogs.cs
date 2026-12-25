using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Vahter.App.Resources;
using Vahter.App.ViewModels;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <param name="IsDangerous">Случайный Enter должен отменять, а не соглашаться.</param>
/// <param name="Path">Где лежит программа. null, если вопрос не про один процесс.</param>
public sealed record Question(
    string Title,
    string Message,
    string ConfirmText,
    bool IsDangerous,
    PathLine? Path = null,
    IReadOnlyList<QuestionDetail>? Details = null);

public sealed record QuestionDetail(string Text, PathLine Path);

/// <summary>Путь к файлу программы: по одному имени разные программы не отличить.</summary>
/// <param name="Full">null, если Windows его не сообщила.</param>
public sealed record PathLine(string? Full)
{
    private const int MaxLength = 72;

    public string Text => Full is null ? Strings.PathUnknown : Format.Shorten(Full, MaxLength);
}

public enum ExitAnswer
{
    Cancel,
    ResumeAndExit,
    LeaveFrozen,
}

public interface IDialogs
{
    Task<bool> ConfirmAsync(Question question);

    /// <summary>false, если человек передумал. Отмеченные ядра остаются в <paramref name="cores"/>.</summary>
    Task<bool> ChooseCoresAsync(CoresViewModel cores);

    Task<ExitAnswer> AskBeforeExitAsync(string message);
}

/// <summary>Диалоги внутри окна, как в «Параметрах».</summary>
public sealed class ContentDialogs : IDialogs
{
    // Шире обычного: три длинные кнопки иначе обрезаются
    private const double ExitWidth = 600;

    public ContentDialogHost? Host { get; set; }

    public async Task<bool> ConfirmAsync(Question question)
    {
        var dialog = Create(question.Title, new QuestionView { DataContext = question }, question.ConfirmText);
        if (question.IsDangerous)
            dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task<bool> ChooseCoresAsync(CoresViewModel cores)
    {
        var dialog = Create(cores.Title, new CoresView { DataContext = cores }, Strings.Apply);

        // IsPrimaryButtonEnabled не подходит: шаблон диалога такую кнопку прячет, а она должна остаться на месте
        dialog.Opened += (_, _) =>
        {
            if (dialog.Template.FindName("PrimaryButton", dialog) is ButtonBase apply)
                apply.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(cores.CanApply)) { Source = cores });
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task<ExitAnswer> AskBeforeExitAsync(string message)
    {
        var question = new Question(Strings.ExitTitle, message, Strings.ExitResume, IsDangerous: false);
        var dialog = Create(question.Title, new QuestionView { DataContext = question, Width = ExitWidth }, question.ConfirmText);
        dialog.SecondaryButtonText = Strings.ExitLeave;
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => ExitAnswer.ResumeAndExit,
            ContentDialogResult.Secondary => ExitAnswer.LeaveFrozen,
            _ => ExitAnswer.Cancel,
        };
    }

    private ContentDialog Create(string title, object content, string confirmText)
    {
        var dialog = new ContentDialog(Host)
        {
            Title = title,
            Content = content,
            PrimaryButtonText = confirmText,
            CloseButtonText = Strings.Cancel,
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.SetResourceReference(ContentDialog.TitleTemplateProperty, "DialogTitle");
        return dialog;
    }
}
