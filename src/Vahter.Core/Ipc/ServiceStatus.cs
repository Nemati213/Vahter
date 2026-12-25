using Vahter.Core.History;

namespace Vahter.Core.Ipc;

/// <param name="StartedAtUtc">Когда запущена служба.</param>
/// <param name="Events">Откуда служба узнаёт о запуске процессов. На снимках короткие процессы теряются.</param>
/// <param name="LostEvents">Сколько событий Windows потеряла с запуска службы.</param>
/// <param name="ActionsEnabled">Разрешены ли действия через службу. По умолчанию нет.</param>
/// <param name="History">Что с файлом истории.</param>
/// <param name="HistoryBytes">Размер истории на диске.</param>
public sealed record ServiceStatus(
    DateTime StartedAtUtc,
    ProcessEventOrigin Events,
    long LostEvents,
    bool ActionsEnabled,
    HistoryState History,
    long HistoryBytes);
