using Vahter.Core.Processes;

namespace Vahter.Core.Usage;

public enum FocusState
{
    /// <summary>Узнать не удалось. В истории это пробел.</summary>
    Unknown,

    /// <summary>Рабочий стол, панель задач, меню «Пуск», блокировка, погашенный экран или запрос прав администратора.</summary>
    Nobody,

    Program,
}

/// <summary>Чьё окно активно прямо сейчас. Заголовка и содержимого окна здесь нет намеренно.</summary>
/// <param name="State">Известно ли, чьё.</param>
/// <param name="Key">Процесс. Только при <see cref="FocusState.Program"/>.</param>
public readonly record struct FocusSample(FocusState State, ProcessKey Key)
{
    public static readonly FocusSample Unknown;

    public static readonly FocusSample Nobody = new(FocusState.Nobody, default);

    public static FocusSample Of(ProcessKey key) => new(FocusState.Program, key);
}

/// <summary>Следит за активным окном.</summary>
public interface IFocusSource
{
    /// <summary>
    /// Приходит при каждой смене окна и ещё раз в несколько секунд, даже если ничего не сменилось. Не в потоке интерфейса.
    /// </summary>
    event Action<FocusSample>? Observed;

    /// <summary>Повторный вызов ничего не меняет.</summary>
    void Start();
}
