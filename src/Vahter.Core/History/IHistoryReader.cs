using Vahter.Core.Journal;
using Vahter.Core.Processes;

namespace Vahter.Core.History;

/// <summary>Чем именно грузили ноутбук.</summary>
public enum LoadKind
{
    Cpu,

    /// <summary>Выделенная память.</summary>
    Memory,

    /// <summary>Чтение и запись вместе, включая сеть и каналы.</summary>
    Io,
}

public enum HistoryState
{
    /// <summary>Файл не открылся, истории нет.</summary>
    Unavailable,

    /// <summary>Файл создала более новая версия Vahter. Его не трогаем.</summary>
    CreatedByNewerVersion,

    Ready,
}

/// <summary>Один процесс за весь запрошенный отрезок.</summary>
/// <param name="CpuTime">Время процессора по всем ядрам.</param>
/// <param name="PeakPrivateBytes">Самая большая выделенная память.</param>
/// <param name="PeakWorkingSetBytes">Самая большая память в оперативке.</param>
public sealed record ConsumerRow(
    ProcessKey Key,
    string ImageName,
    string? ImagePath,
    TimeSpan CpuTime,
    long PeakPrivateBytes,
    long PeakWorkingSetBytes,
    long ReadBytes,
    long WriteBytes);

/// <param name="Rows">По убыванию того, о чём спросили.</param>
/// <param name="Gaps">Пробелы внутри отрезка, по порядку. Самые короткие, которых на графике не видно, не показаны.</param>
public sealed record TopConsumers(IReadOnlyList<ConsumerRow> Rows, IReadOnlyList<HistoryGap> Gaps);

/// <param name="FromUtc">Начало шага. Первый шаг может начаться чуть раньше запрошенного.</param>
/// <param name="CpuPercent">Средняя загрузка за шаг, доля всей машины от 0 до 100.</param>
/// <param name="PeakCpuPercent">Самая большая загрузка за шаг.</param>
/// <param name="PrivateBytes">Самая большая выделенная память за шаг.</param>
/// <param name="WorkingSetBytes">Самая большая память в оперативке за шаг.</param>
public sealed record HistoryPoint(
    DateTime FromUtc,
    double CpuPercent,
    double PeakCpuPercent,
    long PrivateBytes,
    long WorkingSetBytes,
    long ReadBytes,
    long WriteBytes);

/// <param name="Step">Сколько времени в одной точке.</param>
/// <param name="Points">По порядку. Точки нет и пробела нет: процесс в это время почти ничего не делал.</param>
/// <param name="Gaps">Пробелы внутри отрезка, по порядку. Короче одного шага не показаны.</param>
public sealed record ProcessHistory(TimeSpan Step, IReadOnlyList<HistoryPoint> Points, IReadOnlyList<HistoryGap> Gaps);

/// <summary>
/// Чтение истории. Можно вызывать из любого потока. Последняя минута может быть ещё не записана.
/// Не прочиталось или <see cref="State"/> не <see cref="HistoryState.Ready"/>: <see cref="IOException"/>.
/// </summary>
public interface IHistoryReader
{
    HistoryState State { get; }

    /// <summary>Размер на диске.</summary>
    long SizeBytes { get; }

    Task<TopConsumers> GetTopAsync(TimeRange range, LoadKind by, int limit, CancellationToken cancellationToken);

    /// <summary>Шаг выбирает сам, чтобы точек вышло не больше <paramref name="maxPoints"/>. Старое хранится грубее.</summary>
    Task<ProcessHistory> GetProcessAsync(ProcessKey key, TimeRange range, int maxPoints, CancellationToken cancellationToken);

    /// <summary>Свежие первыми.</summary>
    Task<IReadOnlyList<JournalEntry>> GetActionsAsync(TimeRange range, int limit, CancellationToken cancellationToken);

    /// <summary>Свежие первыми.</summary>
    Task<IReadOnlyList<MemoryEvent>> GetMemoryEventsAsync(TimeRange range, int limit, CancellationToken cancellationToken);
}
