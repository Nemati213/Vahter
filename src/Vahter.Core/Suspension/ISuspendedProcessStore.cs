using Vahter.Core.Processes;

namespace Vahter.Core.Suspension;

/// <param name="Key">Процесс.</param>
/// <param name="ImageName">Имя, чтобы показать его после сбоя.</param>
/// <param name="Count">Сколько приостановок поставил «Вахтер».</param>
/// <param name="SuspendedAtUtc">Когда заморожен.</param>
public sealed record SuspendedProcess(ProcessKey Key, string ImageName, int Count, DateTime SuspendedAtUtc);

/// <summary>
/// Список замороженных на диске. Переживает падение «Вахтера»: при следующем запуске
/// по нему предлагают разморозку.
/// </summary>
public interface ISuspendedProcessStore
{
    IReadOnlyList<SuspendedProcess> GetAll();

    SuspendedProcess? Find(ProcessKey key);

    /// <summary>Возвращает false, если записать на диск не вышло. Тогда замораживать нельзя.</summary>
    bool TrySet(SuspendedProcess process);

    void Remove(ProcessKey key);

    /// <summary>Убирает тех, кого уже нет в снимке.</summary>
    void Prune(ProcessSnapshot snapshot);
}
