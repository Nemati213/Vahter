using Vahter.Core.Actions;
using Vahter.Core.Processes;

namespace Vahter.Core.Rules;

/// <summary>
/// Понижает приоритет тяжёлой работе и возвращает как было. Кого тормозить и когда возвращать, решает <see cref="BackgroundWatcher"/>.
/// </summary>
/// <remarks>
/// Тот, кого запустил приторможенный, получает пониженный приоритет от него, и возврат родителя ребёнка не поднимает.
/// Поэтому таких детей надо находить и возвращать отдельно.
/// Методы звать по одному: своей блокировки здесь нет.
/// </remarks>
/// <param name="controller">Действия со строгой политикой правил и без службы.</param>
/// <param name="priorityOf">Приоритет процесса сейчас, null, если не узнать.</param>
/// <param name="snapshots">Свой, ни с кем не общий. Нужен перед выходом: ждать следующего кадра уже некогда.</param>
/// <param name="store">Кому понизили, на диске: после сбоя вернуть приоритет сможет следующий запуск.</param>
/// <param name="ruleName">Как правило названо в журнале.</param>
/// <param name="time">Часы.</param>
public sealed class SlowKeeper(
    IProcessController controller,
    Func<ProcessKey, ProcessPriority?> priorityOf,
    IProcessSnapshotSource snapshots,
    ISlowedStore store,
    string ruleName,
    TimeProvider time)
{
    /// <summary>
    /// Самых занятых берём, пока остальные вместе не заберут меньше этой доли машины. Лёгкий процесс того же файла
    /// процессор не держит, а на забитом процессоре с пониженным приоритетом почти встал бы.
    /// </summary>
    private const double RestPercent = 1;

    // Windows не даёт вернуть приоритет: дальше просить бесполезно, а каждая просьба это строка в журнале
    private const int MaxFailures = 3;

    private const int MaxLastPasses = 3;

    // Время создания процесса Windows ставит с шагом своих часов, оно бывает чуть раньше настоящего
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(100);

    private readonly ActionInitiator _by = ActionInitiator.Rule(ruleName);

    // Кому приоритет не поменять, хотя политика пускает
    private readonly HashSet<ProcessKey> _refused = [];

    // О ком уже спрашивали, не достался ли ему пониженный приоритет: снизит себе сам потом, это его дело
    private readonly HashSet<ProcessKey> _asked = [];

    // null, пока список на диске не прочитан
    private Dictionary<ProcessKey, Entry>? _entries;

    /// <summary>Возвращать некого и следить не за кем.</summary>
    public bool IsIdle => Load() is not { Count: > 0 };

    /// <summary>Понижает приоритет тем, из-за кого работа тяжёлая. Повторный вызов берёт только новых.</summary>
    /// <returns>Скольким понизили сейчас.</returns>
    public int Slow(BackgroundJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        if (Load() is not { } entries)
            return 0;

        var at = time.GetUtcNow().UtcDateTime;
        var chosen = FindHeavy(job, entries).Where(key => !_refused.Contains(key) && priorityOf(key) == ProcessPriority.Normal).ToList();
        if (chosen.Count == 0)
            return 0;

        // Только что возвращённый мог успеть кого-то запустить, поэтому его прежнее время остаётся
        foreach (var key in chosen)
            entries[key] = new Entry(entries.GetValueOrDefault(key)?.From ?? at);

        // Запись раньше действия: лишняя запись безвредна, а забытый процесс так и остался бы медленным
        if (!TrySave(entries))
        {
            chosen.ForEach(key => entries.Remove(key));
            return 0;
        }

        var count = 0;
        foreach (var key in chosen)
        {
            var result = controller.SetPriority(key, ProcessPriority.BelowNormal, _by);
            if (result.Succeeded)
            {
                count++;
                continue;
            }

            entries.Remove(key);
            if (result.Outcome != ActionOutcome.AlreadyExited)
                _refused.Add(key);
        }

        // Иначе после перезапуска Vahter счёл бы своим приоритет, который программа выбрала сама
        if (count < chosen.Count)
            TrySave(entries);

        return count;
    }

    /// <summary>Возвращает приоритет всем, кого тормозить больше не надо, и тем, кому он достался от них.</summary>
    /// <param name="processes">Кто сейчас жив.</param>
    /// <param name="wanted">Кто должен остаться приторможенным.</param>
    public void Settle(IReadOnlyCollection<ProcessSample> processes, IReadOnlySet<ProcessKey> wanted)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(wanted);

        if (Load() is not { Count: > 0 } entries)
            return;

        var isChanged = Adopt(processes, entries);
        var alive = processes.Select(process => process.Key).ToHashSet();
        foreach (var (key, entry) in entries.ToList())
        {
            // Кого вернули в прошлый раз, нужен был ещё на один кадр: он мог успеть кого-то запустить
            if (!alive.Contains(key) || entry.Until is not null)
            {
                entries.Remove(key);
            }
            else if (!wanted.Contains(key))
            {
                Return(key, entry);
                isChanged = true;
            }
        }

        _refused.IntersectWith(alive);
        _asked.IntersectWith(alive);
        if (isChanged || entries.Count == 0)
            TrySave(entries);
    }

    /// <summary>Возвращает приоритет всем сразу, не дожидаясь кадра: Vahter закрывается.</summary>
    public void ReturnAll()
    {
        if (Load() is not { Count: > 0 } entries)
            return;

        foreach (var (key, entry) in entries.Where(x => x.Value.Until is null))
            Return(key, entry);
        TrySave(entries);

        // Кого запустили с последнего кадра, в записях нет
        for (var pass = 0; pass < MaxLastPasses && entries.Count > 0; pass++)
        {
            if (TryCapture() is not { } snapshot)
                return;
            Settle(snapshot.Processes, new HashSet<ProcessKey>());
        }
    }

    private static IEnumerable<ProcessKey> FindHeavy(BackgroundJob job, Dictionary<ProcessKey, Entry> entries)
    {
        var others = job.Members
            .Where(node => entries.GetValueOrDefault(node.Key) is not { Until: null })
            .OrderByDescending(node => node.Own.CpuPercent)
            .ToList();
        var left = others.Sum(node => node.Own.CpuPercent);
        foreach (var node in others)
        {
            if (left < RestPercent)
                yield break;

            left -= node.Own.CpuPercent;
            yield return node.Key;
        }
    }

    /// <summary>Находит тех, кто получил пониженный приоритет от приторможенного.</summary>
    private bool Adopt(IReadOnlyCollection<ProcessSample> processes, Dictionary<ProcessKey, Entry> entries)
    {
        var byPid = new Dictionary<int, ProcessKey>();
        foreach (var key in entries.Keys)
            byPid[key.Pid] = key;

        // По порядку запуска: внук идёт после ребёнка
        var first = entries.Values.Min(entry => entry.From) - ClockStep;
        var isFound = false;
        foreach (var process in processes.Where(x => x.Key.StartedAtUtc >= first).OrderBy(x => x.Key.CreateTime))
        {
            if (entries.ContainsKey(process.Key)
                || !byPid.TryGetValue(process.ParentPid, out var parent)
                || process.Key.CreateTime < parent.CreateTime
                || !entries[parent].Covers(process.Key.StartedAtUtc)
                || !_asked.Add(process.Key)
                || priorityOf(process.Key) != ProcessPriority.BelowNormal)
            {
                continue;
            }

            entries.Add(process.Key, new Entry(process.Key.StartedAtUtc));
            byPid[process.Key.Pid] = process.Key;
            isFound = true;
        }

        return isFound;
    }

    private void Return(ProcessKey key, Entry entry)
    {
        // Приоритет уже другой: его сменила сама программа или человек. Или процесс закрылся
        if (priorityOf(key) == ProcessPriority.BelowNormal)
        {
            var result = controller.SetPriority(key, ProcessPriority.Normal, _by);
            if (result.Outcome is not (ActionOutcome.Done or ActionOutcome.AlreadyExited) && ++entry.Failures < MaxFailures)
                return;
        }

        entry.Until = time.GetUtcNow().UtcDateTime;
    }

    private Dictionary<ProcessKey, Entry>? Load()
    {
        if (_entries is null && store.Get() is { } saved)
        {
            _entries = [];
            foreach (var process in saved)
                _entries[process.Key] = new Entry(process.AtUtc);
        }

        return _entries;
    }

    private bool TrySave(Dictionary<ProcessKey, Entry> entries) =>
        store.TrySet([.. entries.Where(x => x.Value.Until is null).Select(x => new SlowedProcess(x.Key, x.Value.From))]);

    private ProcessSnapshot? TryCapture()
    {
        try
        {
            return snapshots.Capture();
        }
        catch (Exception)
        {
            // Vahter закрывается, и чужая ошибка не должна этому помешать. Тех, о ком знали, уже вернули
            return null;
        }
    }

    /// <param name="from">С какого времени приоритет понижен.</param>
    private sealed class Entry(DateTime from)
    {
        public DateTime From { get; } = from;

        /// <summary>Когда вернули. null: ещё понижен.</summary>
        public DateTime? Until { get; set; }

        /// <summary>Сколько раз вернуть не вышло.</summary>
        public int Failures { get; set; }

        /// <summary>Был ли приоритет понижен в это время: запущенный тогда получил бы такой же.</summary>
        public bool Covers(DateTime atUtc) => atUtc >= From - ClockStep && (Until is not { } until || atUtc <= until + ClockStep);
    }
}
