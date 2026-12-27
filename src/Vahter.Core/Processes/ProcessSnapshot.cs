namespace Vahter.Core.Processes;

/// <summary>Все процессы на один момент времени.</summary>
/// <param name="CapturedAtUtc">Время по часам, для показа и журнала.</param>
/// <param name="Timestamp">Монотонная метка <see cref="TimeProvider.GetTimestamp"/>, для расчёта скоростей.</param>
/// <param name="Processes">Показания процессов. PID 0 (бездействие системы) сюда не входит.</param>
public sealed record ProcessSnapshot(
    DateTime CapturedAtUtc,
    long Timestamp,
    IReadOnlyList<ProcessSample> Processes)
{
    /// <summary>Сколько все ядра вместе простояли без дела, единицы по 100 нс. Счётчик накопительный. null: неизвестно.</summary>
    public long? IdleTime { get; init; }
}
