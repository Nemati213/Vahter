using System.Collections.Concurrent;
using Vahter.Core.Actions;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;
using Vahter.Native;

namespace Vahter.Service.Requests;

/// <summary>
/// Действия над процессами с правами службы. Решению приложения не верит: политику спрашивает заново, от лица того,
/// кто попросил.
/// </summary>
internal sealed class ProcessActions : IDisposable
{
    private readonly ProtectionContext _context;
    private readonly IActionJournal _journal;
    private readonly ISuspendedProcessStore _suspended;
    private readonly TimeProvider _time;
    private readonly bool _enabled;
    private readonly ProcessInspector _inspector = new();
    private readonly NtProcessSnapshotSource _snapshots;

    // Политика не трогает процессы чужого сеанса, поэтому у каждого сеанса она своя. Снимки у них общие: источник
    // сам пускает по одному
    private readonly ConcurrentDictionary<int, ProcessController> _bySession = new();

    /// <param name="context">Что политике надо знать о компьютере. Сеанс в нём не важен.</param>
    /// <param name="enabled">Разрешил ли действия человек с правами администратора.</param>
    /// <param name="journal">Журнал действий.</param>
    /// <param name="suspended">Кого заморозила служба.</param>
    /// <param name="time">Часы.</param>
    public ProcessActions(
        ProtectionContext context, bool enabled, IActionJournal journal, ISuspendedProcessStore suspended, TimeProvider time)
    {
        _context = context;
        _enabled = enabled;
        _journal = journal;
        _suspended = suspended;
        _time = time;
        _snapshots = new NtProcessSnapshotSource(time);

        // Кто закрылся, пока служба не работала, того размораживать уже не придётся
        suspended.Prune(_snapshots.Capture());
    }

    public ServiceResponse Run(ProcessActionRequest request, ServiceCaller caller)
    {
        // Замороженного самой службой разморозить можно всегда: иначе после выключения действий он стоял бы вечно
        if (!_enabled && !(request is ResumeRequest && _suspended.Find(request.Key) is not null))
            return new ErrorResponse(request.Id, ServiceError.ActionsDisabled);

        var controller = _bySession.GetOrAdd(caller.SessionId, Create);
        var by = ActionInitiator.User;
        return request switch
        {
            KillRequest x => Answer(controller.Kill(x.Key, by, x.Confirmed)),
            KillTreeRequest x => new TreeResponse(x.Id, controller.KillTree(x.Key, by, x.Confirmed)),
            SuspendRequest x => Answer(controller.Suspend(x.Key, by, x.Confirmed)),
            ResumeRequest x => Answer(controller.Resume(x.Key, by)),
            SetPriorityRequest x => Answer(controller.SetPriority(x.Key, x.Priority, by, x.Confirmed)),
            SetAffinityRequest x => Answer(controller.SetAffinity(x.Key, x.Mask, by, x.Confirmed)),
            _ => new ErrorResponse(request.Id, ServiceError.BadRequest),
        };

        ActionResponse Answer(ActionResult result) => new(request.Id, result);
    }

    public void Dispose() => _snapshots.Dispose();

    private ProcessController Create(int session) => new(
        new ProtectionPolicy(_inspector, _context with { SessionId = session, MustKnowOwner = true }),
        new ProcessAccess(),
        _snapshots,
        _inspector,
        _journal,
        _suspended,
        _time);
}
