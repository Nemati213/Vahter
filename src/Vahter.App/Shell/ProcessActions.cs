using Vahter.App.Resources;
using Vahter.App.ViewModels;
using Vahter.Core.Actions;
using Vahter.Core.Ipc;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Wpf.Ui.Controls;

namespace Vahter.App.Shell;

/// <summary>Действия по команде человека: вопрос, само действие в фоне, ответ понятным текстом.</summary>
public sealed class ProcessActions(
    IProcessController controller,
    IProcessAccess access,
    IProcessDescriber describer,
    IProcessMonitor monitor,
    IServiceClient service,
    EcoKeeper eco,
    IDialogs dialogs,
    Notice notice,
    Func<RefusalReason, string> reasonText)
{
    public async Task KillAsync(ProcessKey key, string name)
    {
        var question = new Question(
            Format.Text(Strings.KillTitle, name, key.Pid), Strings.KillMessage, Strings.Kill, IsDangerous: false, await FindPathAsync(key));
        if (await dialogs.ConfirmAsync(question))
        {
            await RunAsync(key, name, Strings.KillDone, Strings.KillFailed,
                confirmed => controller.Kill(key, ActionInitiator.User, confirmed));
        }
    }

    public async Task SuspendAsync(ProcessKey key, string name)
    {
        var question = new Question(
            Format.Text(Strings.SuspendTitle, name), Strings.SuspendMessage, Strings.Suspend, IsDangerous: false, await FindPathAsync(key));
        if (await dialogs.ConfirmAsync(question))
        {
            await RunAsync(key, name, Strings.SuspendDone, Strings.SuspendFailed,
                confirmed => controller.Suspend(key, ActionInitiator.User, confirmed));
        }
    }

    /// <summary>Останавливает потоки, которые Windows добавила после заморозки. Вопроса нет: заморозить программу человек уже решил.</summary>
    public Task SuspendRestAsync(ProcessKey key, string name) =>
        RunAsync(key, name, Strings.SuspendDone, Strings.SuspendFailed,
            confirmed => controller.Suspend(key, ActionInitiator.User, confirmed));

    public Task ResumeAsync(ProcessKey key, string name) =>
        RunAsync(key, name, Strings.ResumeDone, Strings.ResumeFailed, _ => controller.Resume(key, ActionInitiator.User));

    /// <returns>null, если узнать нельзя.</returns>
    public Task<ProcessPriority?> GetPriorityAsync(ProcessKey key) => Task.Run(() =>
    {
        using var process = access.OpenVerified(key, ProcessRights.None);
        return process?.GetPriority();
    });

    public Task SetPriorityAsync(ProcessKey key, string name, ProcessPriority priority) =>
        RunAsync(key, name, Strings.PriorityDone, Strings.PriorityFailed,
            confirmed => controller.SetPriority(key, priority, ActionInitiator.User, confirmed));

    /// <summary>
    /// Экономичный режим для всей программы и всего, что она запустит позже. Вопроса нет: снять его можно тем же флажком.
    /// </summary>
    /// <param name="programId">Какая программа из последнего кадра.</param>
    /// <param name="name">Её имя.</param>
    /// <param name="isOn">Включить или снять.</param>
    /// <returns>Включён ли режим теперь.</returns>
    public async Task<bool> TurnEcoAsync(string programId, string name, bool isOn)
    {
        var change = await Task.Run(() => eco.Turn(programId, isOn));
        monitor.RequestRefresh();
        switch (change)
        {
            case null:
                notice.Show(InfoBarSeverity.Error, Strings.RulesNotSaved);
                break;
            case { Program: null } or { Root.Outcome: ActionOutcome.AlreadyExited }:
                notice.Show(InfoBarSeverity.Informational, Format.Text(Strings.AlreadyExited, name));
                break;
            case { Root: { Reason: not RefusalReason.None } root }:
                Refuse(name, root.Reason);
                break;
            case { Root.Succeeded: false }:
                notice.Show(InfoBarSeverity.Warning, Format.Text(
                    change.Root.Outcome == ActionOutcome.AccessDenied ? Strings.EcoDenied : isOn ? Strings.EcoFailed : Strings.EcoOffPartly, name));
                break;
            case { Left: > 0 }:
                notice.Show(InfoBarSeverity.Warning, Format.Text(isOn ? Strings.EcoOnPartly : Strings.EcoOffPartly, name, change.Left));
                break;
            default:
                notice.Show(InfoBarSeverity.Success, Format.Text(
                    !isOn ? Strings.EcoOff : change.Program.IsOneRun ? Strings.EcoOnOneRun : Strings.EcoOn, name));
                break;
        }

        return change is null ? !isOn : isOn && change is { Program: not null, Root.Succeeded: true };
    }

    /// <summary>Показывает, на каких ядрах процесс работает сейчас, и меняет их, если человек согласился.</summary>
    public async Task ChooseCoresAsync(ProcessKey key, string name)
    {
        var (isAlive, affinity) = await Task.Run(() =>
        {
            // Без права на изменение: чтобы посмотреть, оно не нужно
            using var process = access.OpenVerified(key, ProcessRights.None);
            return (process is not null, process?.GetAffinity());
        });
        if (affinity is not { SystemMask: not 0 } current)
        {
            notice.Show(isAlive ? InfoBarSeverity.Warning : InfoBarSeverity.Informational,
                Format.Text(isAlive ? Strings.CoresUnknown : Strings.AlreadyExited, name));
            return;
        }

        var cores = new CoresViewModel(name, current);
        if (await dialogs.ChooseCoresAsync(cores) && cores.CanApply)
        {
            var mask = cores.Mask;
            await RunAsync(key, name, Strings.CoresDone, Strings.CoresFailed,
                confirmed => controller.SetAffinity(key, mask, ActionInitiator.User, confirmed));
        }
    }

    /// <summary>Сначала показывает, что закроется и что будет пропущено, и только потом закрывает.</summary>
    public async Task KillTreeAsync(IReadOnlyList<ProcessKey> roots, string name)
    {
        var (plans, items) = await Task.Run(() =>
        {
            var found = roots.Select(controller.PlanKillTree).ToList();

            // План перечисляет только потомков, корень в нём отдельно.
            // У программы несколько корней, и один может лежать внутри дерева другого
            var all = found.SelectMany(plan => plan.Items
                    .Select(item => (Item: item, WillClose: item.Verdict.Allowed))
                    .Prepend((Item: new TreePlanItem(plan.Root, name, plan.RootVerdict), WillClose: CanClose(plan))))
                .DistinctBy(entry => entry.Item.Key)
                .Select(entry => (entry.WillClose, Detail: Describe(entry.Item, entry.WillClose)))
                .ToList();
            return (found, all);
        });

        if (!plans.Exists(CanClose))
        {
            Refuse(name, plans[0].RootVerdict.Reason);
            return;
        }

        plans.RemoveAll(plan => !CanClose(plan));
        var closing = items.Count(item => item.WillClose);
        var message = Format.Count(closing, Strings.KillTreeMessageOne, Strings.KillTreeMessageFew, Strings.KillTreeMessageMany);
        if (closing < items.Count)
        {
            message += " " + Format.Count(items.Count - closing,
                Strings.KillTreeSkippedOne, Strings.KillTreeSkippedFew, Strings.KillTreeSkippedMany);
        }

        foreach (var reason in plans.Where(NeedsConfirmation).Select(plan => plan.RootVerdict.Reason).Distinct())
            message += Environment.NewLine + reasonText(reason);

        // Пропущенные сверху: ради них список и показан
        var question = new Question(
            Format.Text(Strings.KillTreeTitle, name),
            message,
            Format.Text(Strings.KillTreeButton, Format.Processes(closing)),
            IsDangerous: true,
            Details: [.. items.OrderBy(item => item.WillClose).Select(item => item.Detail)]);
        if (!await dialogs.ConfirmAsync(question))
            return;

        var results = await Task.Run(() => plans
            .Select(plan => (plan.Root, Result: controller.KillTree(plan.Root, ActionInitiator.User, NeedsConfirmation(plan))))
            .SelectMany(tree => tree.Result.Items.Prepend(new TreeResultItem(tree.Root, name, tree.Result.Root)))
            .DistinctBy(item => item.Key)
            .ToList());
        monitor.RequestRefresh();
        await ReportTreeAsync(name, results);
    }

    private static bool CanClose(TreePlan plan) => plan.RootVerdict.Kind != VerdictKind.Refused;

    private static bool NeedsConfirmation(TreePlan plan) => plan.RootVerdict.Kind == VerdictKind.NeedsConfirmation;

    private QuestionDetail Describe(TreePlanItem item, bool willClose)
    {
        var text = willClose
            ? Format.Text(Strings.NameWithPid, item.ImageName, item.Key.Pid)
            : Format.Text(Strings.KillTreeItemSkipped, item.ImageName, item.Key.Pid, reasonText(item.Verdict.Reason));
        return new QuestionDetail(text, new PathLine(describer.Describe(item.Key).ImagePath));
    }

    private Task<PathLine> FindPathAsync(ProcessKey key) => Task.Run(() => new PathLine(describer.Describe(key).ImagePath));

    private async Task ReportTreeAsync(string name, List<TreeResultItem> items)
    {
        var closed = items.Count(item => item.Result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited);
        if (closed == 0)
        {
            // Не закрылся корень, значит не тронут никто: важно не число, а почему
            await ReportAsync(name, items[0].Result, Strings.KillDone, Strings.KillFailed);
            return;
        }

        var left = items.Where(item => item.Result.Outcome is not (ActionOutcome.Done or ActionOutcome.AlreadyExited))
            .Select(item => item.ImageName).Distinct().ToList();
        var done = Format.Count(closed, Strings.KillTreeDoneOne, Strings.KillTreeDoneFew, Strings.KillTreeDoneMany);
        if (left.Count == 0)
            notice.Show(InfoBarSeverity.Success, done);
        else
            notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.KillTreePartly, done, string.Join(", ", left)));
    }

    private async Task RunAsync(ProcessKey key, string name, string done, string failed, Func<bool, ActionResult> action)
    {
        var result = await Task.Run(() => action(false));
        if (result.Outcome == ActionOutcome.NeedsConfirmation)
        {
            var question = new Question(
                Format.Text(Strings.ConfirmTitle, name),
                reasonText(result.Reason),
                Strings.ConfirmAnyway,
                IsDangerous: true,
                await FindPathAsync(key));
            if (!await dialogs.ConfirmAsync(question))
                return;
            result = await Task.Run(() => action(true));
        }

        monitor.RequestRefresh();
        await ReportAsync(name, result, done, failed);
    }

    private async Task ReportAsync(string name, ActionResult result, string done, string failed)
    {
        switch (result.Outcome)
        {
            case ActionOutcome.Done:
                notice.Show(InfoBarSeverity.Success, Format.Text(done, name));
                break;
            case ActionOutcome.AlreadyExited:
                notice.Show(InfoBarSeverity.Informational, Format.Text(Strings.AlreadyExited, name));
                break;
            case ActionOutcome.AccessDenied:
                notice.Show(InfoBarSeverity.Error, Format.Text(await ExplainDeniedAsync(), name));
                break;
            case ActionOutcome.Failed:
                notice.Show(InfoBarSeverity.Error, Format.Text(failed, name));
                break;
            default:
                Refuse(name, result.Reason);
                break;
        }
    }

    /// <summary>Прав не хватило, и служба не помогла. Человеку надо знать, можно ли это исправить.</summary>
    private async Task<string> ExplainDeniedAsync() =>
        await service.SendAsync(new GetStatusRequest(1), CancellationToken.None) switch
        {
            StatusResponse { Status.ActionsEnabled: false } => Strings.AccessDeniedServiceOff,
            StatusResponse => Strings.AccessDeniedForService,
            _ => Strings.AccessDenied,
        };

    private void Refuse(string name, RefusalReason reason) =>
        notice.Show(InfoBarSeverity.Warning, Format.Text(Strings.Refused, name, reasonText(reason)));
}
