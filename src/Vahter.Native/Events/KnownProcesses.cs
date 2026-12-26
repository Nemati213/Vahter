using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Native.Events;

/// <summary>О ком уже рассказали. Сверяется со снимком и находит тех, кого пропустили.</summary>
internal sealed class KnownProcesses(Func<ProcessKey, string?> pathOf)
{
    private readonly HashSet<ProcessKey> _known = [];

    // Рассказали без пути: снимок увидел процесс раньше события, а спросить путь уже было не у кого
    private readonly HashSet<ProcessKey> _pathless = [];
    private HashSet<ProcessKey> _missing = [];

    /// <returns>false, если о нём уже рассказали всё. Рассказали без пути: событие повторить, путь есть в нём.</returns>
    public bool Add(ProcessKey key) => _known.Add(key) || _pathless.Remove(key);

    /// <returns>false, если о нём не знали.</returns>
    public bool Remove(ProcessKey key)
    {
        _pathless.Remove(key);
        return _known.Remove(key);
    }

    /// <param name="snapshot">Свежий снимок.</param>
    /// <param name="patient">
    /// Пропавшего объявлять завершённым только со второго раза подряд: точное событие о нём может быть ещё в пути.
    /// </param>
    public List<ProcessEvent> Reconcile(ProcessSnapshot snapshot, bool patient)
    {
        var now = snapshot.CapturedAtUtc;
        var current = snapshot.Processes.Select(x => x.Key).ToHashSet();
        var missing = _known.Where(x => !current.Contains(x)).ToHashSet();

        var events = new List<ProcessEvent>();
        foreach (var key in missing.Where(x => !patient || _missing.Contains(x)))
        {
            Remove(key);
            events.Add(new ProcessExited(now, key, null));
        }

        _missing = missing;
        foreach (var process in snapshot.Processes.Where(x => _known.Add(x.Key)))
        {
            var path = pathOf(process.Key);
            if (path is null)
                _pathless.Add(process.Key);
            events.Add(new ProcessStarted(now, process.Key, process.ParentPid, process.SessionId, process.ImageName, path));
        }

        return events;
    }
}
