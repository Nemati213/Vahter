using Vahter.Core.Processes;

namespace Vahter.Core.Protection;

public interface IProtectionPolicy
{
    /// <summary>
    /// Можно ли сделать действие с процессом. Процесса уже нет: отказ с <see cref="RefusalReason.Unknown"/>.
    /// </summary>
    ProtectionVerdict Check(ProcessKey key, ProcessAction action);
}
