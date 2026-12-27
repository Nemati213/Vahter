namespace Vahter.Core.Desktop;

/// <summary>Есть ли кому увидеть предупреждение на экране.</summary>
public interface IScreenAttention
{
    /// <summary>
    /// false: экран погашен или заблокирован, на нём игра или показ слайдов, либо за компьютером давно никого нет.
    /// Можно вызывать из любого потока.
    /// </summary>
    bool CanSeeWarning();

    /// <summary>
    /// Экран горит и не заблокирован. Игра и фильм на весь экран сюда входят, даже если мышь давно не трогали.
    /// Можно вызывать из любого потока.
    /// </summary>
    bool IsScreenVisible();
}
