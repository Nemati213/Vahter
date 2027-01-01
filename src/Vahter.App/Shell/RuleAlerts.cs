using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.Core.Rules;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Окно, в котором закрытие по правилу можно отменить. Вызывать из потока интерфейса.</summary>
public interface ICloseWarningView
{
    /// <summary>Прежнее окно, если оно ещё открыто, уступает место новому.</summary>
    /// <param name="warning">Кого закроют.</param>
    /// <param name="cancel">Человек сказал «нет»: кнопкой или закрыв само окно.</param>
    void Show(CloseWarning warning, Action cancel);

    void Hide();
}

/// <summary>Рассказывает человеку, что делают правила: уведомлением у часов и окном отмены.</summary>
public sealed class RuleAlerts : IDisposable
{
    private readonly RuleWatcher _watcher;
    private readonly RuleCloser _closer;
    private readonly LaunchGuard _guard;
    private readonly TrayPresence _tray;
    private readonly ICloseWarningView _view;
    private readonly Notice _notice;
    private readonly IUiThread _ui;
    private bool _disposed;

    public RuleAlerts(
        RuleWatcher watcher, RuleCloser closer, LaunchGuard guard, TrayPresence tray, ICloseWarningView view, Notice notice, IUiThread ui)
    {
        _watcher = watcher;
        _closer = closer;
        _guard = guard;
        _tray = tray;
        _view = view;
        _notice = notice;
        _ui = ui;
        _watcher.Triggered += OnTriggered;
        _closer.WarningChanged += OnWarningChanged;
        _closer.Finished += OnFinished;
        _guard.Finished += OnBanFinished;
    }

    /// <summary>Из потока интерфейса: вместе с подпиской уходит и открытое окно.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _watcher.Triggered -= OnTriggered;
        _closer.WarningChanged -= OnWarningChanged;
        _closer.Finished -= OnFinished;
        _guard.Finished -= OnBanFinished;
        _view.Hide();
    }

    private void OnTriggered(RuleTrigger trigger)
    {
        if (trigger.Reaction != RuleReaction.Warn)
            return;

        var rule = RuleTexts.Of(trigger);
        Tell(Strings.RuleAlertTitle, trigger.Cpu is { } cpu
            ? Format.Text(Strings.RuleAlertCpuText, trigger.ProgramName, rule, Format.Percent(cpu.LimitPercent))
            : Format.Text(Strings.RuleAlertText, trigger.ProgramName, rule,
                Format.Bytes(trigger.PrivateBytes), Format.Bytes(trigger.WorkingSetBytes)));
    }

    private void OnWarningChanged(CloseWarning? warning) => Post(() =>
    {
        if (warning is null)
            _view.Hide();
        else
            _view.Show(warning, () => Cancel(warning));
    });

    private void Cancel(CloseWarning warning)
    {
        if (!_closer.TryCancel(warning.Key))
            _notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.CancelTooLate, warning.ProgramName));
    }

    private void OnFinished(RuleTrigger trigger)
    {
        var rule = RuleTexts.Of(trigger);
        var resident = Format.Bytes(trigger.WorkingSetBytes);
        switch (trigger.Step)
        {
            case RuleStep.Closed:
                Tell(Format.Text(Strings.RuleClosedTitle, trigger.ProgramName), Format.Text(Strings.RuleClosedText, rule, resident));
                break;
            case RuleStep.PartlyClosed:
                Tell(Format.Text(Strings.RulePartlyTitle, trigger.ProgramName), Format.Text(Strings.RuleNotClosedText, rule));
                break;
            case RuleStep.NotClosed:
                Tell(Format.Text(Strings.RuleNotClosedTitle, trigger.ProgramName), Format.Text(Strings.RuleNotClosedText, rule));
                break;
        }
    }

    private void OnBanFinished(RuleTrigger trigger)
    {
        var isClosed = trigger.Step == RuleStep.Closed;
        var title = isClosed ? Strings.RuleClosedTitle
            : trigger.Step == RuleStep.PartlyClosed ? Strings.RulePartlyTitle
            : Strings.RuleNotClosedTitle;
        var text = !isClosed ? Strings.BanNotClosedText
            : trigger.Launch?.StartedBy is { } program ? Format.Text(Strings.BanClosedByText, program)
            : Strings.BanClosedText;
        Tell(Format.Text(title, trigger.ProgramName), text);
    }

    /// <summary>Значка нет, значит окно Vahter на месте, и сказать можно в нём.</summary>
    private void Tell(string title, string text) => Post(() =>
    {
        if (_tray.IsShown)
            _tray.Notify(title, text);
        else
            _notice.Show(InfoBarSeverity.Warning, $"{title}. {text}");
    });

    private void Post(Action action) => _ui.Post(() =>
    {
        if (!_disposed)
            action();
    });
}
