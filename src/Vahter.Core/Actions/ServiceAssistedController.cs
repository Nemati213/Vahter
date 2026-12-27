using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Core.Actions;

/// <summary>
/// Действует своими правами, а если их не хватило, просит службу. Отказ политики службе не передаётся: он окончательный.
/// </summary>
/// <remarks>
/// Служба недоступна или действия ей не разрешены: ответ прежний, «нет прав». Свой журнал ведёт и приложение, и служба.
/// </remarks>
/// <param name="own">Действия с правами приложения.</param>
/// <param name="service">Канал к службе.</param>
/// <param name="suspended">Список замороженных приложения: по нему оно предлагает разморозку, кто бы ни заморозил.</param>
/// <param name="inspector">Имя процесса для этого списка.</param>
/// <param name="time">Часы.</param>
public sealed class ServiceAssistedController(
    IProcessController own,
    IServiceClient service,
    ISuspendedProcessStore suspended,
    IProcessInspector inspector,
    TimeProvider time) : IProcessController
{
    // Код Windows «не удалось записать»: до неё самой дело не дошло
    private const int WriteFault = 29;

    public ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        var result = own.Kill(key, by, confirmed);
        return IsDenied(result) ? ForgetIfGone(key, Ask(new KillRequest(1, key, confirmed)) ?? result) : result;
    }

    public TreePlan PlanKillTree(ProcessKey root) => own.PlanKillTree(root);

    public TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false)
    {
        var tree = own.KillTree(root, by, confirmed);
        if (IsDenied(tree.Root))
            return AskTree(root, confirmed) ?? tree;

        // Корень закрылся, а под ним остались ветки, на которые прав не хватило
        var items = new List<TreeResultItem>();
        var isHelping = true;
        var isHelped = false;
        foreach (var item in tree.Items)
        {
            if (isHelping && IsDenied(item.Result))
            {
                if (AskTree(item.Key, confirmed: false) is { } branch)
                {
                    items.Add(item with { Result = branch.Root });
                    items.AddRange(branch.Items);
                    isHelped = true;
                    continue;
                }

                // Служба не помогла с одной веткой, не поможет и с остальными
                isHelping = false;
            }

            items.Add(item);
        }

        if (isHelped)
            NoticeExits(items);
        return tree with { Items = items };
    }

    public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        var result = own.Suspend(key, by, confirmed);
        if (!IsDenied(result))
            return result;

        // Запись раньше просьбы: после сбоя между ними лишняя запись безвредна, а о забытом процессе никто бы не напомнил
        var isNew = suspended.Find(key) is null;
        var name = inspector.Inspect(key)?.ImageName ?? string.Empty;
        if (isNew && !suspended.TrySet(new SuspendedProcess(key, name, 1, time.GetUtcNow().UtcDateTime)))
            return ActionResult.Failed(WriteFault);

        var answer = Ask(new SuspendRequest(1, key, confirmed)) ?? result;
        if (isNew && !answer.Succeeded)
            suspended.Remove(key);
        return answer;
    }

    public ActionResult Resume(ProcessKey key, ActionInitiator by)
    {
        var result = own.Resume(key, by);
        if (!IsDenied(result))
            return result;

        var answer = Ask(new ResumeRequest(1, key)) ?? result;
        if (answer.Succeeded)
            suspended.Remove(key);
        return ForgetIfGone(key, answer);
    }

    public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false)
    {
        var result = own.SetPriority(key, priority, by, confirmed);
        return IsDenied(result) ? Ask(new SetPriorityRequest(1, key, priority, confirmed)) ?? result : result;
    }

    public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false)
    {
        var result = own.SetAffinity(key, mask, by, confirmed);
        return IsDenied(result) ? Ask(new SetAffinityRequest(1, key, mask, confirmed)) ?? result : result;
    }

    /// <summary>Канал к службе такой команды не знает, поэтому ответ «нет прав» окончательный.</summary>
    public ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false) =>
        own.SetSpeed(key, mode, by, confirmed);

    private static bool IsDenied(ActionResult result) => result.Outcome == ActionOutcome.AccessDenied;

    /// <summary>null, если служба не ответила или не взялась.</summary>
    private ActionResult? Ask(ProcessActionRequest request) => (Send(request) as ActionResponse)?.Result;

    private TreeResult? AskTree(ProcessKey root, bool confirmed)
    {
        if (Send(new KillTreeRequest(1, root, confirmed)) is not TreeResponse { Result: var tree })
            return null;

        ForgetIfGone(root, tree.Root);
        foreach (var item in tree.Items)
            ForgetIfGone(item.Key, item.Result);
        return tree;
    }

    /// <summary>
    /// Кто пропал вслед за закрытыми службой, тот не остался: conhost выходит сам, но только после последней программы
    /// в своей консоли.
    /// </summary>
    private void NoticeExits(List<TreeResultItem> items)
    {
        var started = time.GetTimestamp();
        while (true)
        {
            var isWaiting = false;
            for (var i = 0; i < items.Count; i++)
            {
                // Сам Vahter никуда не денется, ждать его незачем
                var result = items[i].Result;
                if (result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited || result.Reason == RefusalReason.Self)
                    continue;

                if (inspector.Inspect(items[i].Key) is null)
                    items[i] = items[i] with { Result = ActionResult.AlreadyExited };
                else
                    isWaiting = true;
            }

            if (!isWaiting || time.GetElapsedTime(started) >= ProcessController.ExitPatience)
                return;

            Thread.Sleep(ProcessController.ExitPollMilliseconds);
        }
    }

    // Методы контроллера и так ждут систему и зовутся только из фоновых потоков
    private ServiceResponse Send(ServiceRequest request) =>
        service.SendAsync(request, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Закрытого размораживать уже не придётся.</summary>
    private ActionResult ForgetIfGone(ProcessKey key, ActionResult result)
    {
        if (result.Outcome is ActionOutcome.AlreadyExited or ActionOutcome.Done && inspector.Inspect(key) is null)
            suspended.Remove(key);
        return result;
    }
}
