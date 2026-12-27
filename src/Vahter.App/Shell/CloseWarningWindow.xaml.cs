using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using Vahter.App.Resources;
using Vahter.Core.Rules;

namespace Vahter.App.Shell;

/// <summary>
/// Маленькое окно в углу поверх остальных: через минуту программу закроют, и это ещё можно отменить. Уведомлению это
/// не доверить: кнопки в нём нет, а «Не беспокоить» спрячет его совсем. Фокус у человека окно не забирает.
/// </summary>
public partial class CloseWarningWindow : Window
{
    private const double Gap = 16;
    private const int MaxOthers = 5;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly long _endsAt = Environment.TickCount64 + (long)RuleCloser.Notice.TotalMilliseconds;
    private readonly Action _cancel;
    private bool _isAnswered;

    public CloseWarningWindow(CloseWarning warning, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(warning);

        _cancel = cancel;
        InitializeComponent();
        TitleText.Text = Format.Text(Strings.WarningTitle, warning.ProgramName);
        PathText.Text = new PathLine(warning.ProgramPath).Text;
        MessageText.Text = Format.Text(Strings.WarningMessage, Format.Bytes(warning.WorkingSetBytes));
        OthersText.Text = Format.Text(Strings.WarningOthers, Shorten(warning.Others));
        OthersText.Visibility = warning.Others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowLeft();

        CancelButton.Click += (_, _) => Close();
        SizeChanged += (_, _) => MoveToCorner();
        Loaded += (_, _) => Announce();
        _timer.Tick += (_, _) => ShowLeft();
        _timer.Start();
    }

    /// <summary>Отвечать уже не на что: отсчёт кончился или оборвался сам.</summary>
    public void Dismiss()
    {
        _isAnswered = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _timer.Stop();

        // Закрыли как угодно, хоть Alt+F4: окно убирают, когда программа ещё нужна
        if (_isAnswered)
            return;
        _isAnswered = true;
        _cancel();
    }

    private static string Shorten(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(MaxOthers)) + (names.Count > MaxOthers ? "…" : "");

    /// <summary>Закрывает следующий кадр, а он приходит раз в пять секунд. До него отменить ещё можно.</summary>
    private void ShowLeft()
    {
        var seconds = (int)Math.Ceiling((_endsAt - Environment.TickCount64) / 1000.0);
        LeftText.Text = seconds > 0 ? Format.Text(Strings.WarningLeft, seconds) : Strings.WarningNow;
    }

    private void MoveToCorner()
    {
        var area = SystemParameters.WorkArea;
        (Left, Top) = (area.Right - ActualWidth - Gap, area.Bottom - ActualHeight - Gap);
    }

    private void Announce() => UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseNotificationEvent(
        AutomationNotificationKind.Other,
        AutomationNotificationProcessing.ImportantAll,
        $"{TitleText.Text}. {LeftText.Text}. {MessageText.Text}",
        nameof(CloseWarningWindow));
}

/// <summary>Держит не больше одного окна отмены.</summary>
public sealed class CloseWarningView : ICloseWarningView
{
    internal CloseWarningWindow? Window { get; private set; }

    public void Show(CloseWarning warning, Action cancel)
    {
        Hide();
        Window = new CloseWarningWindow(warning, cancel);
        Window.Show();
    }

    public void Hide()
    {
        Window?.Dismiss();
        Window = null;
    }
}
