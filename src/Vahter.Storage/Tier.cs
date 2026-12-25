using Vahter.Core.Ipc;

namespace Vahter.Storage;

/// <summary>
/// Одна подробность замеров. Каждый замер сразу прибавляется ко всем трём таблицам,
/// поэтому отдельного прореживания нет: старое из подробных таблиц просто удаляется.
/// </summary>
/// <param name="Table">Таблица.</param>
/// <param name="Step">Сколько секунд в одной строке.</param>
/// <param name="Align">
/// К скольким секундам прижато начало строки. У самой подробной таблицы к одной: таймер неточен, и при прижатии
/// к пяти в одну строку попадали бы два замера, а в соседнюю ни одного.
/// </param>
/// <param name="Keep">Сколько хранить.</param>
internal sealed record Tier(string Table, int Step, int Align, TimeSpan Keep)
{
    public static readonly Tier Seconds = new("sample_5s", 5, 1, TimeSpan.FromHours(24));
    public static readonly Tier Minutes = new("sample_1m", 60, 60, TimeSpan.FromDays(7));
    public static readonly Tier Hours = new("sample_1h", 3600, 3600, IpcProtocol.MaxHistoryRange);

    /// <summary>От подробной к грубой.</summary>
    public static readonly IReadOnlyList<Tier> All = [Seconds, Minutes, Hours];

    public long StartOf(long second) => second - (second % Align);
}
