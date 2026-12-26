using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Service.Recording;

/// <summary>Складывает снимки, которые идут раз в секунду, в замеры по <see cref="LoadBatch.Step"/>.</summary>
/// <param name="processors">Логических ядер: загрузка это доля всей машины.</param>
/// <param name="pathOf">Полный путь к файлу процесса, null, если неизвестен.</param>
/// <param name="time">Часы, по которым сняты снимки.</param>
internal sealed class LoadMeter(int processors, Func<ProcessKey, string?> pathOf, TimeProvider time)
{
    /// <summary>Снимки разошлись сильнее: ноутбук спал или служба стояла. Чем он был занят, неизвестно.</summary>
    internal static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(10);

    // Меньше этого за один замер процесс почти ничего не делал. Без порога на диск шло бы в семь раз больше
    private const long MinMemoryChange = 1L << 20;
    private const long MinIoBytes = 64 * 1024;
    private static readonly TimeSpan MinCpu = TimeSpan.FromMilliseconds(50);

    // Большой, но спящий процесс пишется раз в минуту: иначе он пропал бы из ответа «кто занял память»
    private const long LargeMemory = 100L << 20;

    // Таймер срабатывает неточно: пятый снимок может прийти чуть раньше пятой секунды
    private static readonly TimeSpan AlmostStep = LoadBatch.Step - TimeSpan.FromMilliseconds(500);

    private readonly Dictionary<ProcessKey, Work> _work = [];
    private ProcessSnapshot? _previous;
    private DateTime _startedAt;
    private long _largeAtMinute;

    /// <param name="snapshot">Свежий снимок.</param>
    /// <param name="pause">Время, за которое замеров нет. Причину надо искать в журнале сна.</param>
    /// <returns>Готовый замер, если набралось пять секунд или пришлось прерваться.</returns>
    public LoadBatch? Add(ProcessSnapshot snapshot, out TimeRange? pause)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        pause = null;
        LoadBatch? ready = null;
        if (_previous is { } previous)
        {
            var passed = snapshot.CapturedAtUtc - previous.CapturedAtUtc;
            if (passed > TimeSpan.Zero && passed <= MaxPause)
            {
                Accumulate(previous, snapshot, passed);
                _previous = snapshot;
                return snapshot.CapturedAtUtc - _startedAt >= AlmostStep ? Close(snapshot.CapturedAtUtc) : null;
            }

            // Отрезок со сном внутри разрезаем. Часы, переведённые назад, пробела не оставляют
            ready = Close(previous.CapturedAtUtc);
            if (passed > TimeSpan.Zero)
                pause = new TimeRange(previous.CapturedAtUtc, snapshot.CapturedAtUtc);
        }

        _previous = snapshot;
        _startedAt = snapshot.CapturedAtUtc;
        return ready;
    }

    /// <summary>Отдаёт начатый замер, не дожидаясь пяти секунд: служба останавливается.</summary>
    public LoadBatch? Finish() => _previous is { } last ? Close(last.CapturedAtUtc) : null;

    private void Accumulate(ProcessSnapshot previous, ProcessSnapshot current, TimeSpan passed)
    {
        // Загрузку делим на время по монотонным часам: стенные могли чуть подвести
        var elapsed = time.GetElapsedTime(previous.Timestamp, current.Timestamp);
        if (elapsed <= TimeSpan.Zero)
            elapsed = passed;

        var before = new Dictionary<ProcessKey, ProcessSample>(previous.Processes.Count);
        foreach (var sample in previous.Processes)
            before[sample.Key] = sample;
        var byPid = new Dictionary<int, ProcessKey>(current.Processes.Count);
        foreach (var sample in current.Processes)
            byPid[sample.Key.Pid] = sample.Key;

        foreach (var now in current.Processes)
        {
            // Нового в прошлом снимке не было: всё, что он успел, он успел после него
            var old = before.GetValueOrDefault(now.Key);
            if (!_work.TryGetValue(now.Key, out var work))
            {
                work = new Work { PrivateAtStart = old?.PrivateBytes ?? 0 };
                _work.Add(now.Key, work);
            }

            var cpu = new TimeSpan(Math.Max(0, now.KernelTime + now.UserTime - (old?.KernelTime ?? 0) - (old?.UserTime ?? 0)));
            work.Last = now;
            work.Parent = ParentOf(now, byPid) ?? work.Parent;
            work.Cpu += cpu;
            work.PeakCpu = Math.Max(work.PeakCpu, Math.Clamp(cpu / elapsed / processors * 100, 0, 100));
            work.Read += Math.Max(0, now.ReadBytes - (old?.ReadBytes ?? 0));
            work.Written += Math.Max(0, now.WriteBytes - (old?.WriteBytes ?? 0));
        }
    }

    /// <summary>Настоящий родитель создан раньше ребёнка. Иначе его PID достался другому процессу.</summary>
    private static ProcessKey? ParentOf(ProcessSample child, Dictionary<int, ProcessKey> byPid) =>
        byPid.TryGetValue(child.ParentPid, out var parent) && parent != child.Key && parent.CreateTime <= child.Key.CreateTime
            ? parent
            : null;

    private LoadBatch? Close(DateTime endUtc)
    {
        var range = new TimeRange(_startedAt, endUtc);
        var minute = _startedAt.Ticks / TimeSpan.TicksPerMinute;
        var withLarge = minute != _largeAtMinute;

        var items = new List<ProcessLoad>();
        foreach (var work in _work.Values)
        {
            if (!work.IsNoticeable && !(withLarge && work.Last.PrivateBytes >= LargeMemory))
                continue;

            var last = work.Last;
            items.Add(new ProcessLoad
            {
                Key = last.Key,
                Parent = work.Parent,
                ImageName = last.ImageName,
                ImagePath = pathOf(last.Key),
                CpuTime = work.Cpu,
                PeakCpuPercent = work.PeakCpu,
                PrivateBytes = last.PrivateBytes,
                WorkingSetBytes = last.WorkingSetBytes,
                ReadBytes = work.Read,
                WriteBytes = work.Written,
            });
        }

        _work.Clear();
        _startedAt = endUtc;
        if (!range.IsValid || items.Count == 0)
            return null;

        _largeAtMinute = minute;
        return new LoadBatch(range, items);
    }

    private sealed class Work
    {
        public required long PrivateAtStart { get; init; }

        public ProcessSample Last { get; set; } = null!;

        public ProcessKey? Parent { get; set; }

        public TimeSpan Cpu { get; set; }

        public double PeakCpu { get; set; }

        public long Read { get; set; }

        public long Written { get; set; }

        public bool IsNoticeable =>
            Cpu >= MinCpu || Read + Written >= MinIoBytes || Math.Abs(Last.PrivateBytes - PrivateAtStart) >= MinMemoryChange;
    }
}
