namespace Vahter.Core.Desktop;

/// <param name="Tip">Подсказка над значком.</param>
/// <param name="Open">Пункт меню, который показывает окно.</param>
/// <param name="Exit">Пункт меню, который закрывает Vahter совсем.</param>
public sealed record TrayTexts(string Tip, string Open, string Exit);

/// <summary>
/// Значок у часов. Все события приходят внутри обработки сообщения Windows: в обработчике работу только ставить в очередь.
/// </summary>
public interface ITrayIcon : IDisposable
{
    /// <summary>Значок на месте. false: прятать окно нельзя, вернуть его будет нечем.</summary>
    bool IsShown { get; }

    /// <summary>Просят показать окно: щелчок по значку, по уведомлению или пункт меню.</summary>
    event Action? OpenRequested;

    event Action? ExitRequested;

    /// <summary>Проводник перезапустился, и значка больше нет. Поставить его заново можно сразу.</summary>
    event Action? Vanished;

    /// <returns>false, если панели задач нет или она ещё не готова. Так бывает сразу после входа в Windows.</returns>
    bool TryShow(TrayTexts texts);

    /// <summary>Уведомление Windows. Режим «Не беспокоить» может его не показать.</summary>
    void Notify(string title, string text);
}
