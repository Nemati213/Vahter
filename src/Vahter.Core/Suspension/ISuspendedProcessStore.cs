using Vahter.Core.Processes;

namespace Vahter.Core.Suspension;

/// <param name="Key">Процесс.</param>
/// <param name="ImageName">Имя, чтобы показать его после сбоя.</param>
/// <param name="Count">Сколько приостановок поставил Vahter.</param>
/// <param name="SuspendedAtUtc">Когда заморожен.</param>
public sealed record SuspendedProcess(ProcessKey Key, string ImageName, int Count, DateTime SuspendedAtUtc)
{
    // Запись делается раньше самой заморозки: снимок, снятый между ними, ещё ничего не доказывает
    private static readonly TimeSpan Settling = TimeSpan.FromSeconds(5);

    /// <summary>Сверяет запись со снимком: разморозить процесс мог кто-то другой.</summary>
    /// <param name="sample">Этот же процесс в снимке.</param>
    /// <param name="capturedAtUtc">Когда сделан снимок.</param>
    public FreezeState Judge(ProcessSample sample, DateTime capturedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(sample);

        if (sample.IsSuspended)
            return FreezeState.Frozen;
        if (sample.SuspendedThreadCount > 0)
            return FreezeState.Partly;
        return capturedAtUtc - SuspendedAtUtc < Settling ? FreezeState.Frozen : FreezeState.ResumedOutside;
    }
}

/// <summary>
/// Список замороженных на диске. Переживает падение Vahter: при следующем запуске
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
