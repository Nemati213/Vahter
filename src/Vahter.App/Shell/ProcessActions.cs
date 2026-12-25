using Vahter.App.Resources;
using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Действия по команде человека: вопрос, само действие в фоне, ответ понятным текстом.</summary>
public sealed class ProcessActions(
    IProcessController controller,
    IProcessMonitor monitor,
    IDialogs dialogs,
    Notice notice,
    Func<RefusalReason, string> reasonText)
{
    public async Task KillAsync(ProcessKey key, string name)
    {
        var question = new Question(
            Format.Text(Strings.KillTitle, name, key.Pid), Strings.KillMessage, Strings.Kill, IsDangerous: false);
        if (await dialogs.ConfirmAsync(question))
        {
            await RunAsync(name, Strings.KillDone, Strings.KillFailed,
                confirmed => controller.Kill(key, ActionInitiator.User, confirmed));
        }
    }

    public async Task SuspendAsync(ProcessKey key, string name)
    {
        var question = new Question(
            Format.Text(Strings.SuspendTitle, name), Strings.SuspendMessage, Strings.Suspend, IsDangerous: false);
        if (await dialogs.ConfirmAsync(question))
        {
            await RunAsync(name, Strings.SuspendDone, Strings.SuspendFailed,
                confirmed => controller.Suspend(key, ActionInitiator.User, confirmed));
        }
    }

    public Task ResumeAsync(ProcessKey key, string name) =>
        RunAsync(name, Strings.ResumeDone, Strings.ResumeFailed, _ => controller.Resume(key, ActionInitiator.User));

    public Task SetPriorityAsync(ProcessKey key, string name, ProcessPriority priority) =>
        RunAsync(name, Strings.PriorityDone, Strings.PriorityFailed,
            confirmed => controller.SetPriority(key, priority, ActionInitiator.User, confirmed));

    /// <summary>Сначала показывает, что закроется и что будет пропущено, и только потом закрывает.</summary>
    public async Task KillTreeAsync(IReadOnlyList<ProcessKey> roots, string name)
    {
        var plans = await Task.Run(() => roots.Select(controller.PlanKillTree).ToList());
        if (plans.TrueForAll(plan => plan.RootVerdict.Kind == VerdictKind.Refused))
        {
            Refuse(name, plans[0].RootVerdict.Reason);
            return;
        }

        plans.RemoveAll(plan => plan.RootVerdict.Kind == VerdictKind.Refused);
        var items = plans.SelectMany(plan => plan.Items.Select(item => (item, WillClose: WillClose(plan, item)))).ToList();
        var closing = items.Count(entry => entry.WillClose);
        if (closing == 0)
        {
            notice.Show(InfoBarSeverity.Warning, Strings.KillTreeNothing);
            return;
        }

        var message = Format.Text(Strings.KillTreeMessage, Format.Processes(closing));
        if (closing < items.Count)
            message += " " + Format.Text(Strings.KillTreeSkipped, Format.Processes(items.Count - closing));
        foreach (var plan in plans.Where(plan => plan.RootVerdict.Kind == VerdictKind.NeedsConfirmation))
            message += Environment.NewLine + reasonText(plan.RootVerdict.Reason);

        // Пропущенные сверху: ради них список и показан
        var details = items.OrderBy(entry => entry.WillClose).Select(entry => entry.WillClose
            ? Format.Text(Strings.KillTreeItem, entry.item.ImageName, entry.item.Key.Pid)
            : Format.Text(Strings.KillTreeItemSkipped, entry.item.ImageName, entry.item.Key.Pid, reasonText(entry.item.Verdict.Reason)));
        var question = new Question(
            Format.Text(Strings.KillTreeTitle, name),
            message,
            Format.Text(Strings.KillTreeButton, Format.Processes(closing)),
            IsDangerous: true,
            [.. details]);
        if (!await dialogs.ConfirmAsync(question))
            return;

        var results = await Task.Run(() => plans.Select(plan => controller.KillTree(plan.Root, ActionInitiator.User)).ToList());
        monitor.RequestRefresh();
        ReportTree(results.SelectMany(result => result.Items).ToList());
    }

    private static bool WillClose(TreePlan plan, TreePlanItem item) =>
        item.Verdict.Allowed || (item.Key == plan.Root && item.Verdict.Kind == VerdictKind.NeedsConfirmation);

    private void ReportTree(List<TreeResultItem> items)
    {
        var closed = items.Count(item => item.Result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited);
        var left = items.Where(item => item.Result.Outcome is not (ActionOutcome.Done or ActionOutcome.AlreadyExited))
            .Select(item => item.ImageName).Distinct().ToList();
        if (left.Count == 0)
            notice.Show(InfoBarSeverity.Success, Format.Text(Strings.KillTreeDone, Format.Processes(closed)));
        else
            notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.KillTreePartly, Format.Processes(closed), string.Join(", ", left)));
    }

    private async Task RunAsync(string name, string done, string failed, Func<bool, ActionResult> action)
    {
        var result = await Task.Run(() => action(false));
        if (result.Outcome == ActionOutcome.NeedsConfirmation)
        {
            var question = new Question(
                Format.Text(Strings.ConfirmTitle, name), reasonText(result.Reason), Strings.ConfirmAnyway, IsDangerous: true);
            if (!await dialogs.ConfirmAsync(question))
                return;
            result = await Task.Run(() => action(true));
        }

        monitor.RequestRefresh();
        switch (result.Outcome)
        {
            case ActionOutcome.Done:
                notice.Show(InfoBarSeverity.Success, Format.Text(done, name));
                break;
            case ActionOutcome.AlreadyExited:
                notice.Show(InfoBarSeverity.Informational, Format.Text(Strings.AlreadyExited, name));
                break;
            case ActionOutcome.AccessDenied:
                notice.Show(InfoBarSeverity.Error, Format.Text(Strings.AccessDenied, name));
                break;
            case ActionOutcome.Failed:
                notice.Show(InfoBarSeverity.Error, Format.Text(failed, name));
                break;
            default:
                Refuse(name, result.Reason);
                break;
        }
    }

    private void Refuse(string name, RefusalReason reason) =>
        notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.Refused, name, reasonText(reason)));
}
