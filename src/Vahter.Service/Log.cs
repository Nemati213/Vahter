using Microsoft.Extensions.Logging;

namespace Vahter.Service;

/// <summary>Что служба пишет в журнал Windows. Номера не менять: по ним записи ищут.</summary>
internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Information, "Служба работает. Действия над процессами: {Actions}")]
    public static partial void Started(this ILogger log, string actions);

    [LoggerMessage(2, LogLevel.Warning, "Файл истории недоступен ({State}): служба работает, но ничего не записывает")]
    public static partial void NoHistory(this ILogger log, Core.History.HistoryState state);

    [LoggerMessage(3, LogLevel.Warning, "Windows не дала событий о процессах, служба сравнивает снимки: процессы короче секунды потеряются")]
    public static partial void EventsRefused(this ILogger log, Exception reason);

    [LoggerMessage(4, LogLevel.Warning, "События о процессах остановил кто-то другой, служба открывает их заново")]
    public static partial void EventsStopped(this ILogger log, Exception reason);

    [LoggerMessage(5, LogLevel.Warning, "Время работы программ пока не записывается. Служба повторит через минуту")]
    public static partial void UsageNotSaved(this ILogger log);

    [LoggerMessage(6, LogLevel.Information, "Время работы программ снова записывается")]
    public static partial void UsageSavedAgain(this ILogger log);

    [LoggerMessage(7, LogLevel.Error, "Запрос приложения не выполнен из-за ошибки")]
    public static partial void RequestFailed(this ILogger log, Exception error);

    [LoggerMessage(8, LogLevel.Critical, "Служба остановлена из-за ошибки")]
    public static partial void Crashed(this ILogger log, Exception error);
}
