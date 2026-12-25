namespace Vahter.Core.Memory;

/// <summary>Пороги свободного запаса в процентах, одни для оперативки и предела выделения.</summary>
/// <param name="LowPercent">Ниже этого: мало.</param>
/// <param name="CriticalPercent">Ниже этого: критически мало.</param>
/// <param name="HysteresisPercent">На сколько пунктов выше порога надо подняться, чтобы выйти из уровня.</param>
public sealed record MemoryPressureThresholds(
    double LowPercent = 10,
    double CriticalPercent = 5,
    double HysteresisPercent = 3);
