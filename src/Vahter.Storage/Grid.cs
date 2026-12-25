using Microsoft.Data.Sqlite;
using Vahter.Core.History;

namespace Vahter.Storage;

/// <summary>С какой и по какую секунду есть замеры. Старое из подробных таблиц удаляется раньше.</summary>
/// <param name="Starts">Первая секунда в каждой таблице, в порядке <see cref="Tier.All"/>. null: таблица пуста.</param>
/// <param name="End">Конец последнего замера, по самой подробной таблице, где что-то осталось. null: замеров нет.</param>
internal sealed record Recorded(IReadOnlyList<long?> Starts, long? End)
{
    /// <summary>Начало истории с точностью до самой подробной таблицы, которая его ещё помнит.</summary>
    public long? Start
    {
        get
        {
            var start = Starts[^1];
            for (var i = Starts.Count - 2; i >= 0; i--)
            {
                if (Starts[i] is { } finer && finer < start + Tier.All[i + 1].Step)
                    start = finer;
            }

            return start;
        }
    }

    public static Recorded Read(SqliteConnection connection) => new(
        [.. Tier.All.Select(tier => connection.Number($"SELECT min(t) FROM {tier.Table}"))],
        Tier.All.Select(tier => connection.Number($"SELECT max(t) FROM {tier.Table}") + tier.Step).FirstOrDefault(end => end is not null));

    /// <summary>Помнит ли таблица всё, начиная с этой секунды: или хранит с неё, или ничего ещё не забыла.</summary>
    public bool Remembers(int tier, long from) =>
        Starts[tier] is { } start && (start <= from || start < Starts[^1] + Tier.Hours.Step);
}

/// <summary>Из какой таблицы читать и с каким шагом.</summary>
/// <param name="From">Первая секунда, прижатая к строкам таблицы.</param>
/// <param name="To">Секунда после последней.</param>
internal readonly record struct Grid(Tier Tier, long Step, long From, long To)
{
    /// <summary>Самая подробная таблица, которая помнит весь отрезок и не даёт лишних точек.</summary>
    public static Grid Choose(TimeRange range, int maxPoints, Recorded recorded)
    {
        var first = Units.ToSecond(range.FromUtc);
        var to = Units.ToSecond(range.ToUtc - TimeSpan.FromTicks(1)) + 1;
        for (var i = 0; i < Tier.All.Count; i++)
        {
            var tier = Tier.All[i];
            var from = tier.StartOf(first);
            if (recorded.Remembers(i, from) && to - from <= (long)tier.Step * maxPoints)
                return new Grid(tier, tier.Step, from, to);
        }

        var start = Tier.Hours.StartOf(first);
        var longest = (long)Tier.Hours.Step * maxPoints;
        var hours = (to - start + longest - 1) / longest;
        return new Grid(Tier.Hours, Tier.Hours.Step * hours, start, to);
    }
}
