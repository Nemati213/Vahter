namespace Vahter.Storage;

/// <summary>Настройки, которые меняют только тесты.</summary>
internal sealed record HistoryOptions
{
    /// <summary>Замеры уходят на диск пачкой: одна запись в минуту вместо двенадцати.</summary>
    public TimeSpan FlushInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Как часто удалять то, что старше своего срока.</summary>
    public TimeSpan CleanupInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Как часто искать процессы и программы, о которых больше ничего нет.</summary>
    public TimeSpan UnusedInterval { get; init; } = TimeSpan.FromDays(1);

    public long MaxFileBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Сколько ждать, если файл занят, например резервным копированием.</summary>
    public int BusySeconds { get; init; } = 5;

    /// <summary>Сколько замеров держать в памяти, пока диск не принимает запись: около 15 минут.</summary>
    public int MaxPendingBatches { get; init; } = 180;

    /// <summary>Сколько действий и событий памяти держать в памяти, пока диск не принимает запись.</summary>
    public int MaxPendingRecords { get; init; } = 1000;

    /// <summary>Логических ядер: загрузка в истории это доля всей машины.</summary>
    public int Processors { get; init; } = Environment.ProcessorCount;
}
