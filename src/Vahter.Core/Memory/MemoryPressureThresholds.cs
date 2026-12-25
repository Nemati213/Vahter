namespace Vahter.Core.Memory;

/// <summary>Сколько свободной памяти считать нехваткой: меньшее из доли и объёма.</summary>
/// <param name="Percent">Доля от всего объёма в процентах.</param>
/// <param name="Bytes">Объём, выше которого порог не растёт: десятая часть от 64 ГБ ещё не нехватка.</param>
public readonly record struct MemoryThreshold(double Percent, long Bytes)
{
    public double For(long total) => Math.Min(total * Percent / 100, Bytes);
}

/// <param name="Low">Ниже этого: мало.</param>
/// <param name="Critical">Ниже этого: критически мало.</param>
public sealed record MemoryLimits(MemoryThreshold Low, MemoryThreshold Critical);

public sealed record MemoryPressureThresholds
{
    private const long Gigabyte = 1L << 30;

    public MemoryLimits Physical { get; init; } = new(new(10, 2 * Gigabyte), new(5, 1 * Gigabyte));

    public MemoryLimits Commit { get; init; } = new(new(10, 4 * Gigabyte), new(5, 2 * Gigabyte));

    /// <summary>На сколько надо подняться над порогом, чтобы выйти из уровня. Доля от порога «мало».</summary>
    public double Hysteresis { get; init; } = 0.3;

    /// <summary>
    /// Сколько должна держаться нехватка предела выделения, прежде чем о ней говорить.
    /// Примерно при 90% Windows сама увеличивает файл подкачки, и нехватка проходит.
    /// </summary>
    public TimeSpan CommitLowDelay { get; init; } = TimeSpan.FromSeconds(10);
}
