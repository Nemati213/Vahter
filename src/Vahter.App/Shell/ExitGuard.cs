using Vahter.App.Resources;
using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Suspension;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Перед выходом спрашивает про тех, кого Vahter заморозил и кто до сих пор стоит. Вызывать из потока интерфейса.</summary>
public sealed class ExitGuard(
    ISuspendedProcessStore suspended,
    IProcessAccess access,
    IProcessController controller,
    IProcessMonitor monitor,
    IDialogs dialogs,
    Notice notice)
{
    private const int MaxNames = 5;

    private bool _isAsking;
    private bool _isAllowed;

    /// <summary>Ответ уже получен или завершается сеанс Windows: больше ничего не спрашивать.</summary>
    public bool IsAllowed => _isAllowed;

    /// <summary>Закрывать можно сразу: замороженных нет или ответ уже получен.</summary>
    public bool CanExitNow => _isAllowed || (!_isAsking && suspended.GetAll().Count == 0);

    /// <summary>Завершается сеанс Windows. Задерживать его вопросом нельзя, а список замороженных уже на диске.</summary>
    public void AllowExit() => _isAllowed = true;

    /// <returns>true, если теперь можно закрывать. Пока идёт один вопрос, второй не задаётся и ответ на него false.</returns>
    public async Task<bool> AskAsync()
    {
        if (_isAsking)
            return false;

        _isAsking = true;
        try
        {
            if (await DecideAsync())
                _isAllowed = true;
            return _isAllowed;
        }
        finally
        {
            _isAsking = false;
        }
    }

    private async Task<bool> DecideAsync()
    {
        var frozen = await Task.Run(() => suspended.GetAll().Where(process => IsStanding(process) && IsAlive(process)).ToList());
        if (frozen.Count == 0)
            return true;

        switch (await dialogs.AskBeforeExitAsync(Format.Text(Strings.ExitMessage, Name(frozen))))
        {
            case ExitAnswer.LeaveFrozen:
                return true;
            case ExitAnswer.Cancel:
                return false;
        }

        var stuck = await Task.Run(() => frozen.Where(process => !TryResume(process)).ToList());
        if (stuck.Count == 0)
            return true;

        monitor.RequestRefresh();
        notice.Show(InfoBarSeverity.Error,
            Format.Text(Strings.ExitResumeFailed, string.Join(", ", stuck.Select(process => process.ImageName))));
        return false;
    }

    private static string Name(List<SuspendedProcess> processes)
    {
        var names = string.Join(", ", processes.Take(MaxNames).Select(process => process.ImageName));
        return processes.Count <= MaxNames ? names : Format.Text(Strings.NamesAndMore, names, processes.Count - MaxNames);
    }

    private bool IsStanding(SuspendedProcess process) => monitor.LastFrame?.Judge(process) != FreezeState.ResumedOutside;

    private bool IsAlive(SuspendedProcess process)
    {
        using var opened = access.OpenVerified(process.Key, ProcessRights.None);
        return opened is not null;
    }

    private bool TryResume(SuspendedProcess process) =>
        controller.Resume(process.Key, ActionInitiator.User).Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited;
}
