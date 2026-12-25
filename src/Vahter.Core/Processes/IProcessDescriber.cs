namespace Vahter.Core.Processes;

public interface IProcessDescriber
{
    /// <summary>
    /// Описание процесса. Сам кэширует ответы и выбрасывает из кэша завершившихся через <see cref="Forget"/>.
    /// Никогда не бросает исключений: не узнал, значит null в полях.
    /// </summary>
    ProcessDescription Describe(ProcessKey key);

    void Forget(IReadOnlyCollection<ProcessKey> exited);
}
