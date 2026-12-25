using Vahter.Core.Journal;
using Vahter.Core.Processes;

namespace Vahter.Core.History;

/// <summary>Замер за один промежуток. Только те процессы, которые заметно работали: остальные не пишутся.</summary>
/// <param name="Range">За какое время. Обычно ровно <see cref="Step"/>.</param>
/// <param name="Items">Процессы.</param>
public sealed record LoadBatch(TimeRange Range, IReadOnlyList<ProcessLoad> Items)
{
    /// <summary>На такой промежуток рассчитано хранилище.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromSeconds(5);
}

/// <summary>Сколько процесс израсходовал за промежуток.</summary>
public sealed record ProcessLoad
{
    public required ProcessKey Key { get; init; }

    /// <summary>Настоящий родитель, а не просто его PID. null, если он завершён или неизвестен.</summary>
    public ProcessKey? Parent { get; init; }

    public required string ImageName { get; init; }

    public string? ImagePath { get; init; }

    /// <summary>Время процессора по всем ядрам.</summary>
    public required TimeSpan CpuTime { get; init; }

    /// <summary>Самая большая загрузка внутри промежутка, доля всей машины от 0 до 100.</summary>
    public required double PeakCpuPercent { get; init; }

    /// <summary>Выделенная память в конце промежутка.</summary>
    public required long PrivateBytes { get; init; }

    /// <summary>Память в оперативке в конце промежутка.</summary>
    public required long WorkingSetBytes { get; init; }

    public required long ReadBytes { get; init; }

    public required long WriteBytes { get; init; }
}

public enum GapReason
{
    /// <summary>Vahter не работал или упал.</summary>
    NotRunning,

    /// <summary>Сон или выключенный ноутбук.</summary>
    Away,

    /// <summary>Windows потеряла часть событий.</summary>
    EventsLost,

    /// <summary>Не удалось записать на диск.</summary>
    WriteFailed,
}

/// <summary>Время, за которое данных нет. Показывать пробелом, а не нулём.</summary>
public sealed record HistoryGap(TimeRange Range, GapReason Reason);

/// <summary>Когда не хватало памяти.</summary>
/// <param name="AvailablePhysical">Свободная оперативка, байт.</param>
/// <param name="CommitTotal">Выделено всеми процессами, байт.</param>
/// <param name="CommitLimit">Предел выделения, байт.</param>
/// <param name="Culprits">Кто занимал больше всех, по убыванию.</param>
public sealed record MemoryEvent(
    DateTime AtUtc,
    long AvailablePhysical,
    long CommitTotal,
    long CommitLimit,
    IReadOnlyList<MemoryEventCulprit> Culprits);

public sealed record MemoryEventCulprit(string ImageName, long Bytes);

/// <summary>
/// Запись истории. Можно вызывать из любого потока. Сбой диска не бросает: что не записалось, ждёт следующей попытки,
/// а если ждёт слишком долго, теряется, и в истории остаётся пробел <see cref="GapReason.WriteFailed"/>.
/// </summary>
public interface IHistoryWriter
{
    /// <summary>Ставит в очередь и не ждёт диска. На диск замеры уходят пачкой примерно раз в минуту.</summary>
    void Enqueue(LoadBatch batch);

    /// <summary>Отмечает конец процесса. Если на него ничего не ссылается, запись не нужна.</summary>
    void Enqueue(ProcessExited exited);

    /// <summary>Пишет сразу.</summary>
    Task RecordActionAsync(JournalEntry entry, CancellationToken cancellationToken);

    /// <summary>Пишет сразу.</summary>
    Task RecordMemoryEventAsync(MemoryEvent memory, CancellationToken cancellationToken);

    Task RecordGapAsync(HistoryGap gap, CancellationToken cancellationToken);
}
