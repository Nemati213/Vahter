namespace Vahter.Core.History;

/// <summary>Когда ноутбук спал или был выключен. Источник: журнал Windows, он хранит около недели.</summary>
public interface ISleepLog
{
    /// <summary>
    /// Отрезки, которые кончились после <paramref name="sinceUtc"/>, по порядку и без пересечений.
    /// Запись о сне появляется через несколько секунд после пробуждения.
    /// </summary>
    /// <returns>null, если журнал прочитать не удалось: это не то же самое, что «не спал».</returns>
    IReadOnlyList<TimeRange>? Read(DateTime sinceUtc);
}
