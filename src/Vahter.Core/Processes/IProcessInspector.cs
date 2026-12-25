namespace Vahter.Core.Processes;

public interface IProcessInspector
{
    /// <summary>
    /// Собирает факты с одного дескриптора, сверив время создания.
    /// Возвращает null, если такого процесса уже нет.
    /// Если процесс есть, но открыть его нельзя, возвращает факты с null в неизвестных полях.
    /// </summary>
    ProcessFacts? Inspect(ProcessKey key);
}
