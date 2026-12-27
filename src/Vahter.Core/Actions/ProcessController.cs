using System.Globalization;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Core.Actions;

/// <summary>Политика, открытие со сверкой времени создания, действие, журнал: для каждого процесса и всегда в этом порядке.</summary>
/// <remarks>Методы можно звать из разных потоков. Источник снимков нужен свой, ни с кем не общий.</remarks>
public sealed class ProcessController : IProcessController
{
    // Коды Windows для журнала там, где до самой Windows дело не дошло
    private const int WriteFault = 29;
    private const int GeneralFailure = 31;
    private const int InvalidParameter = 87;
    private const int RetryNeeded = 1237;

    private const int MaxRepeatedSnapshots = 3;
    internal const int ExitPollMilliseconds = 50;

    // Столько ждём выхода закрытых: на одно действие, а не на каждый процесс дерева
    internal static readonly TimeSpan ExitPatience = TimeSpan.FromSeconds(1);

    private readonly IProtectionPolicy _policy;
    private readonly IProcessAccess _access;
    private readonly IProcessSnapshotSource _snapshots;
    private readonly IProcessInspector _inspector;
    private readonly IActionJournal _journal;
    private readonly ISuspendedProcessStore _suspended;
    private readonly TimeProvider _time;

    private readonly Lock _snapshotLock = new();

    // Без неё две одновременные заморозки поставили бы две приостановки при одной записи
    private readonly Lock _suspensionLock = new();

    public ProcessController(
        IProtectionPolicy policy,
        IProcessAccess access,
        IProcessSnapshotSource snapshots,
        IProcessInspector inspector,
        IActionJournal journal,
        ISuspendedProcessStore suspended,
        TimeProvider time)
    {
        _policy = policy;
        _access = access;
        _snapshots = snapshots;
        _inspector = inspector;
        _journal = journal;
        _suspended = suspended;
        _time = time;
    }

    public ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(key);
        var result = Act(key, ProcessAction.Kill, ProcessRights.Terminate, confirmed, TerminateAndWait);
        return Finish(ProcessAction.Kill, target, by, result);
    }

    public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(key);
        lock (_suspensionLock)
        {
            var result = Act(key, ProcessAction.Suspend, ProcessRights.SuspendResume, confirmed, x => SuspendOnce(x, target));
            return Finish(ProcessAction.Suspend, target, by, result);
        }
    }

    public ActionResult Resume(ProcessKey key, ActionInitiator by)
    {
        var target = Look(key);
        lock (_suspensionLock)
        {
            // Своих размораживаем без политики: иначе процесс, о котором факты не прочитались, остался бы замороженным навсегда
            var result = _suspended.Find(key) is { } record
                ? ResumeOwn(record)
                : Act(key, ProcessAction.Resume, ProcessRights.SuspendResume, confirmed: false, static x => x.Resume());
            return Finish(ProcessAction.Resume, target, by, result);
        }
    }

    public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(key);
        var result = Act(key, ProcessAction.SetPriority, ProcessRights.SetInformation, confirmed, x => x.SetPriority(priority));
        return Finish(ProcessAction.SetPriority, target, by, result, priority.ToString());
    }

    public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(key);
        var result = mask == 0
            ? ActionResult.Failed(InvalidParameter)
            : Act(key, ProcessAction.SetAffinity, ProcessRights.SetInformation, confirmed, x => x.SetAffinity(mask));
        return Finish(ProcessAction.SetAffinity, target, by, result, string.Create(CultureInfo.InvariantCulture, $"0x{mask:X}"));
    }

    public ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(key);
        var result = Act(key, ProcessAction.SetSpeed, ProcessRights.SetInformation, confirmed, x => x.SetSpeed(mode));
        return Finish(ProcessAction.SetSpeed, target, by, result, mode.ToString());
    }

    /// <summary>
    /// Корень в списке не повторяется. Потомки процесса, который останется, тоже останутся, поэтому их в списке нет.
    /// </summary>
    public TreePlan PlanKillTree(ProcessKey root)
    {
        var verdict = _policy.Check(root, ProcessAction.KillTree);
        if (Explain(root, verdict) is { } answer)
            Finish(ProcessAction.KillTree, Look(root), ActionInitiator.User, answer);

        // При вопросе о корне потомков считаем: согласится человек, и закроются они все
        if (verdict.Kind == VerdictKind.Refused)
            return new TreePlan(root, verdict, []);

        if (TryCapture() is not { } snapshot)
        {
            Finish(ProcessAction.KillTree, Look(root), ActionInitiator.User, ActionResult.Failed(GeneralFailure));
            return new TreePlan(root, ProtectionVerdict.Refuse(RefusalReason.Unknown), []);
        }

        var items = new List<TreePlanItem>();
        if (Contains(snapshot, root))
        {
            Walk(snapshot, [root], [root], child =>
            {
                var own = _policy.Check(child.Key, ProcessAction.Kill);
                items.Add(new TreePlanItem(child.Key, child.ImageName, own));
                return own.Allowed;
            });
        }

        return new TreePlan(root, verdict, items);
    }

    /// <summary>
    /// Корень в списке не повторяется. Если он не закрылся, потомков никто не трогает;
    /// так же и с ветками внутри дерева.
    /// </summary>
    public TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false)
    {
        var target = Look(root);

        // Снимок до закрытия: потом связь с корнем уже не восстановить
        if (TryCapture() is not { } snapshot)
            return new TreeResult(Finish(ProcessAction.KillTree, target, by, ActionResult.Failed(GeneralFailure)), []);

        var items = new List<TreeResultItem>();
        var seen = new HashSet<ProcessKey> { root };

        // Кого не закрыли: номер в items и кто это. В журнал они попадут в конце, когда станет ясен исход
        var left = new List<(int Index, Target Target)>();

        // Закрытые держим открытыми до конца: пока дескриптор жив, их PID никому не достанется,
        // и новый процесс с таким PID родителя точно их ребёнок
        var closed = new List<IVerifiedProcess>();
        try
        {
            var rootResult = Finish(ProcessAction.KillTree, target, by, Close(root, ProcessAction.KillTree, confirmed, closed));
            if (!IsGone(rootResult))
                return new TreeResult(rootResult, items);

            // Корня нет в снимке: его PID там может носить чужой процесс
            if (Contains(snapshot, root))
                CloseChildren(snapshot, [root], canClose: true);

            // Последний снимок никого не закрывает, а только называет тех, кого не успели
            for (var pass = 0; pass <= MaxRepeatedSnapshots; pass++)
            {
                if (TryCapture() is not { } fresh
                    || !CloseChildren(fresh, closed.ConvertAll(x => x.Key), canClose: pass < MaxRepeatedSnapshots))
                {
                    break;
                }
            }

            WaitForExits();
            foreach (var (index, node) in left)
                Finish(ProcessAction.Kill, node, by, items[index].Result);

            return new TreeResult(rootResult, items);
        }
        finally
        {
            foreach (var process in closed)
                process.Dispose();
        }

        bool CloseChildren(ProcessSnapshot current, List<ProcessKey> parents, bool canClose)
        {
            var before = items.Count;
            Walk(current, parents, seen, child =>
            {
                var node = new Target(child.Key, child.ImageName, _inspector.Inspect(child.Key)?.ImagePath);
                var result = canClose
                    ? Close(child.Key, ProcessAction.Kill, confirmed: false, closed)
                    : Forbid(child.Key, ProcessAction.Kill, confirmed: false) ?? ActionResult.Failed(RetryNeeded);
                if (IsGone(result))
                    Finish(ProcessAction.Kill, node, by, result);
                else
                    left.Add((items.Count, node));

                items.Add(new TreeResultItem(child.Key, child.ImageName, result));
                return IsGone(result);
            });
            return items.Count > before;
        }

        // Закрытые выходят не мгновенно, а conhost пропадает сам вслед за последней программой в своей консоли
        void WaitForExits()
        {
            var started = _time.GetTimestamp();
            foreach (var process in closed)
                process.WaitForExit(Remaining());

            // Сам Vahter никуда не денется, ждать его незачем
            var waiting = left.FindAll(x => items[x.Index].Result.Reason != RefusalReason.Self);
            while (true)
            {
                foreach (var (index, node) in waiting)
                {
                    if (_inspector.Inspect(node.Key) is null)
                        items[index] = items[index] with { Result = ActionResult.AlreadyExited };
                }

                waiting.RemoveAll(x => IsGone(items[x.Index].Result));
                if (waiting.Count == 0 || Remaining() == TimeSpan.Zero)
                    return;

                Thread.Sleep(ExitPollMilliseconds);
            }

            TimeSpan Remaining()
            {
                var rest = ExitPatience - _time.GetElapsedTime(started);
                return rest > TimeSpan.Zero ? rest : TimeSpan.Zero;
            }
        }
    }

    /// <summary>Обходит потомков сверху вниз. В детей процесса заходит, только если <paramref name="visit"/> ответил true.</summary>
    private static void Walk(
        ProcessSnapshot snapshot,
        List<ProcessKey> parents,
        HashSet<ProcessKey> seen,
        Func<ProcessSample, bool> visit)
    {
        var byParent = snapshot.Processes.ToLookup(x => x.ParentPid);
        var queue = new Queue<ProcessKey>(parents);
        while (queue.TryDequeue(out var parent))
        {
            foreach (var child in byParent[parent.Pid])
            {
                // Ребёнок старше родителя: PID родителя достался другому процессу
                if (child.Key.CreateTime < parent.CreateTime || !seen.Add(child.Key))
                    continue;

                if (visit(child))
                    queue.Enqueue(child.Key);
            }
        }
    }

    private static bool Contains(ProcessSnapshot snapshot, ProcessKey key) => snapshot.Processes.Any(x => x.Key == key);

    /// <summary>Не вышел за отведённое время: всё равно закрыт, Windows его уже не вернёт.</summary>
    private static ActionResult TerminateAndWait(IVerifiedProcess process)
    {
        var result = process.Terminate();
        if (result.Succeeded)
            process.WaitForExit(ExitPatience);

        return result;
    }

    private static bool IsGone(ActionResult result) => result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited;

    /// <summary>Закрывает один процесс дерева. Закрытый остаётся в <paramref name="closed"/>, освобождает его вызвавший.</summary>
    private ActionResult Close(ProcessKey key, ProcessAction action, bool confirmed, List<IVerifiedProcess> closed)
    {
        if (Forbid(key, action, confirmed) is { } stop)
            return stop;

        var process = _access.OpenVerified(key, ProcessRights.Terminate);
        if (process is null)
            return ActionResult.AlreadyExited;

        var result = process.Terminate();
        if (IsGone(result))
            closed.Add(process);
        else
            process.Dispose();

        return result;
    }

    private ActionResult Act(
        ProcessKey key,
        ProcessAction action,
        ProcessRights rights,
        bool confirmed,
        Func<IVerifiedProcess, ActionResult> act)
    {
        if (Forbid(key, action, confirmed) is { } stop)
            return stop;

        using var process = _access.OpenVerified(key, rights);
        return process is null ? ActionResult.AlreadyExited : act(process);
    }

    /// <summary>null, если политика пропускает.</summary>
    private ActionResult? Forbid(ProcessKey key, ProcessAction action, bool confirmed)
    {
        var verdict = _policy.Check(key, action);
        return confirmed && verdict.Kind == VerdictKind.NeedsConfirmation ? null : Explain(key, verdict);
    }

    /// <summary>Решение политики как исход действия. null, если она пропускает.</summary>
    private ActionResult? Explain(ProcessKey key, ProtectionVerdict verdict)
    {
        if (verdict.Allowed)
            return null;

        if (verdict.Kind == VerdictKind.NeedsConfirmation)
            return ActionResult.NeedsConfirmation(verdict.Reason);

        // Для политики исчезнувший процесс тоже «неизвестный», а человеку надо сказать, что он уже закрылся
        return verdict.Reason == RefusalReason.Unknown && _inspector.Inspect(key) is null
            ? ActionResult.AlreadyExited
            : ActionResult.Refused(verdict.Reason);
    }

    private ActionResult SuspendOnce(IVerifiedProcess process, Target target)
    {
        // Приостановки Vahter, которые ещё действуют. Записи мало: разморозить мог кто-то другой
        SuspendedProcess? active = null;
        if (_suspended.Find(target.Key) is { } known)
        {
            if (TryCapture() is not { } snapshot)
                return ActionResult.Failed(GeneralFailure);
            if (snapshot.Processes.FirstOrDefault(x => x.Key == target.Key) is not { } sample)
                return ActionResult.AlreadyExited;
            if (sample.IsSuspended)
                return ActionResult.Done;

            // Часть потоков стоит: прежняя приостановка на месте, работают только новые потоки
            active = sample.SuspendedThreadCount > 0 ? known : null;
        }

        // Запись раньше заморозки: после сбоя между ними лишняя разморозка безвредна, а забытый процесс так и стоял бы
        var record = new SuspendedProcess(
            target.Key, target.Name ?? string.Empty, (active?.Count ?? 0) + 1, _time.GetUtcNow().UtcDateTime);
        if (!_suspended.TrySet(record))
            return ActionResult.Failed(WriteFault);

        var result = process.Suspend();
        if (result.Succeeded)
            return result;

        if (active is null)
            _suspended.Remove(target.Key);
        else
            _suspended.TrySet(active);

        return result;
    }

    private ActionResult ResumeOwn(SuspendedProcess record)
    {
        using var process = _access.OpenVerified(record.Key, ProcessRights.SuspendResume);
        if (process is null)
            return ActionResult.AlreadyExited;

        for (var left = record.Count; left > 0; left--)
        {
            var result = process.Resume();
            if (!result.Succeeded)
                return result;

            // Остаток пишется после каждого шага, чтобы сбой посередине его не потерял
            if (left > 1)
                _suspended.TrySet(record with { Count = left - 1 });
        }

        _suspended.Remove(record.Key);
        return ActionResult.Done;
    }

    private Target Look(ProcessKey key)
    {
        var facts = _inspector.Inspect(key);
        return new Target(key, facts?.ImageName, facts?.ImagePath);
    }

    private ActionResult Finish(ProcessAction action, Target target, ActionInitiator by, ActionResult result, string? argument = null)
    {
        var killed = result.Succeeded && action is ProcessAction.Kill or ProcessAction.KillTree;
        if (killed || result.Outcome == ActionOutcome.AlreadyExited)
            _suspended.Remove(target.Key);

        _journal.Write(new JournalEntry
        {
            AtUtc = _time.GetUtcNow().UtcDateTime,
            Action = action,
            Target = target.Key,
            TargetName = target.Name,
            TargetPath = target.Path,
            Initiator = by,
            Result = result,
            Argument = argument,
        });

        return result;
    }

    private ProcessSnapshot? TryCapture()
    {
        lock (_snapshotLock)
        {
            try
            {
                return _snapshots.Capture();
            }
            catch (Exception)
            {
                // Посреди закрытия дерева исключение потеряло бы итог по уже закрытым процессам
                return null;
            }
        }
    }

    private readonly record struct Target(ProcessKey Key, string? Name, string? Path);
}
