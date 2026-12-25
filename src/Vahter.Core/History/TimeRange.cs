namespace Vahter.Core.History;

/// <summary>Отрезок времени. Начало входит, конец нет.</summary>
public readonly record struct TimeRange(DateTime FromUtc, DateTime ToUtc)
{
    public TimeSpan Duration => ToUtc - FromUtc;

    /// <summary>Обе границы в UTC, начало раньше конца.</summary>
    public bool IsValid => FromUtc.Kind == DateTimeKind.Utc && ToUtc.Kind == DateTimeKind.Utc && FromUtc < ToUtc;
}
