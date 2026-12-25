namespace Vahter.Core.Ipc;

/// <summary>
/// Договор приложения и службы: версия, имя канала и пределы.
/// Меняется набор команд или их поля: поднять <see cref="Version"/>.
/// </summary>
public static class IpcProtocol
{
    public const int Version = 1;

    public const string PipeName = "Vahter.v1";

    public const int MaxRequestBytes = 4 * 1024;

    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>Глубина JSON в обе стороны.</summary>
    public const int MaxJsonDepth = 8;

    public const int MaxClients = 4;

    public const int ActionsPerSecond = 5;

    /// <summary>Сколько действий подряд проходит без ожидания.</summary>
    public const int ActionBurst = 20;

    public const int ReadsPerSecond = 20;

    /// <summary>Строк в одном ответе. Столько помещается в <see cref="MaxResponseBytes"/> и с самыми длинными путями.</summary>
    public const int MaxRows = 500;

    /// <summary>Точек на одном графике. Шаг хранилище выбирает так, чтобы их было не больше.</summary>
    public const int MaxHistoryPoints = 2000;

    /// <summary>Отрезков активного окна в одном запросе. Столько помещается в <see cref="MaxRequestBytes"/>.</summary>
    public const int MaxFocusIntervals = 30;

    /// <summary>Сколько служба ждёт первый запрос, <see cref="HelloRequest"/>.</summary>
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(2);

    /// <summary>За сколько должен прийти остаток кадра после первого байта.</summary>
    public static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Молчит дольше: служба закрывает подключение.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Как часто приложение сообщает об активном окне.</summary>
    public static readonly TimeSpan FocusReportInterval = TimeSpan.FromSeconds(30);

    /// <summary>Отрезки старше служба не берёт, а приложение не хранит.</summary>
    public static readonly TimeSpan MaxFocusAge = TimeSpan.FromMinutes(10);

    /// <summary>Неделя с запасом на перевод часов.</summary>
    public static readonly TimeSpan MaxUsageRange = TimeSpan.FromDays(8);

    /// <summary>Столько хранятся самые грубые замеры.</summary>
    public static readonly TimeSpan MaxHistoryRange = TimeSpan.FromDays(180);
}
