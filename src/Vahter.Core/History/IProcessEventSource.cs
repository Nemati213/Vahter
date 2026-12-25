using Vahter.Core.Processes;

namespace Vahter.Core.History;

public enum ProcessEventOrigin
{
    /// <summary>Разница снимков раз в секунду. Процессы короче секунды теряются.</summary>
    Snapshots,

    /// <summary>События Windows. Нужны повышенные права.</summary>
    Etw,
}

public abstract record ProcessEvent(DateTime AtUtc);

/// <param name="AtUtc">Когда служба о нём узнала. Начало процесса лежит в <paramref name="Key"/>.</param>
/// <param name="ParentPid">PID родителя, как его записала Windows. Сам по себе ничего не доказывает.</param>
/// <param name="ImageName">Имя файла на момент запуска.</param>
/// <param name="ImagePath">Полный путь в виде C:\... null, если узнать не удалось.</param>
public sealed record ProcessStarted(
    DateTime AtUtc,
    ProcessKey Key,
    int ParentPid,
    int SessionId,
    string ImageName,
    string? ImagePath) : ProcessEvent(AtUtc);

/// <param name="AtUtc">Когда процесс вышел. На снимках: когда его не нашли, то есть до секунды позже.</param>
/// <param name="ExitCode">null, если источник его не знает.</param>
public sealed record ProcessExited(DateTime AtUtc, ProcessKey Key, int? ExitCode) : ProcessEvent(AtUtc);

/// <summary>
/// Часть событий пропала между <paramref name="SinceUtc"/> и <c>AtUtc</c>: в истории это пробел.
/// Следом источник сам сверяется со снимком и досылает, кого пропустил.
/// </summary>
public sealed record ProcessEventsLost(DateTime AtUtc, DateTime SinceUtc) : ProcessEvent(AtUtc);

/// <summary>Запуск и завершение процессов.</summary>
public interface IProcessEventSource : IAsyncDisposable
{
    ProcessEventOrigin Origin { get; }

    long LostEvents { get; }

    /// <summary>
    /// Сначала отдаёт всех, кто уже запущен, потом новых. Один и тот же <see cref="ProcessStarted"/> может прийти дважды:
    /// события и снимок пересекаются. Читать может только один.
    /// </summary>
    IAsyncEnumerable<ProcessEvent> ReadAllAsync(CancellationToken cancellationToken);
}
