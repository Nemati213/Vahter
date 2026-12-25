namespace Vahter.Core.History;

/// <summary>Программа в учёте времени: один файл, а не дерево процессов.</summary>
/// <param name="Key">Не меняется при обновлении программы. Не разбирать и не показывать.</param>
/// <param name="Name">Имя для показа.</param>
/// <param name="Path">Файл, который видели последним: по нему берётся значок.</param>
public sealed record UsageProgram(string Key, string Name, string Path);

/// <param name="Running">Хоть один процесс программы был запущен. Пересечения объединены.</param>
/// <param name="Active">Её окно было активным.</param>
public sealed record ProgramTime(UsageProgram Program, TimeSpan Running, TimeSpan Active);

/// <summary>Прибавка к одной четверти часа, а не итог за неё.</summary>
/// <param name="StartUtc">Начало четверти, кратно 15 минутам.</param>
/// <param name="RunKnown">За сколько времени известно, что было запущено.</param>
/// <param name="FocusKnown">За сколько времени известно активное окно.</param>
/// <param name="Away">Сон и выключенный ноутбук.</param>
public sealed record UsageQuarter(
    DateTime StartUtc,
    IReadOnlyList<ProgramTime> Programs,
    TimeSpan RunKnown,
    TimeSpan FocusKnown,
    TimeSpan Away);

/// <summary>Докуда досчитано. null, если счёта ещё не было.</summary>
/// <param name="RunUntilUtc">Запущенные программы. После перезапуска службы счёт идёт отсюда.</param>
/// <param name="FocusUntilUtc">Активное окно: более ранние отрезки уже учтены.</param>
public sealed record UsageProgress(DateTime? RunUntilUtc, DateTime? FocusUntilUtc);

/// <param name="SeenActive">Её окно хоть раз было активным, пусть и не в этот отрезок. Остальные считаются фоновыми.</param>
public sealed record UsageRow(UsageProgram Program, TimeSpan Running, TimeSpan Active, bool SeenActive);

/// <summary>
/// Время работы программ. Пробел это длина отрезка без <paramref name="Away"/> и без известного времени.
/// </summary>
/// <param name="Rows">По убыванию активного времени, затем времени «запущена».</param>
/// <param name="Omitted">Сколько программ не поместилось в предел.</param>
/// <param name="RunKnown">За сколько времени известно, что было запущено.</param>
/// <param name="FocusKnown">За сколько времени известно активное окно. Ноль: показывать «нет данных», а не ноль.</param>
/// <param name="Away">Сон и выключенный ноутбук.</param>
public sealed record UsageReport(
    IReadOnlyList<UsageRow> Rows,
    int Omitted,
    TimeSpan RunKnown,
    TimeSpan FocusKnown,
    TimeSpan Away);

/// <summary>
/// Хранит суммы по четвертям часа. Можно вызывать из любого потока.
/// Не записалось или не прочиталось: <see cref="IOException"/>.
/// </summary>
public interface IUsageStore
{
    Task<UsageProgress> GetProgressAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Прибавляет и сдвигает границу одной транзакцией: после сбоя время не потеряется и не посчитается дважды.
    /// При исключении не записано ничего, и ту же прибавку надо повторить.
    /// </summary>
    Task AddAsync(IReadOnlyList<UsageQuarter> quarters, UsageProgress progress, CancellationToken cancellationToken);

    /// <param name="range">Считаются четверти, которые начались внутри него, поэтому соседние отрезки складываются без повторов.</param>
    /// <param name="limit">Сколько программ вернуть.</param>
    Task<UsageReport> ReadAsync(TimeRange range, int limit, CancellationToken cancellationToken);
}
