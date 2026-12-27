using Vahter.Core.Processes;

namespace Vahter.Core.Actions;

/// <summary>Открытый процесс, чья личность проверена. Пока он открыт, его PID никому не достанется.</summary>
public interface IVerifiedProcess : IDisposable
{
    ProcessKey Key { get; }

    ActionResult Terminate();

    /// <summary>Ждёт, пока процесс выйдет: после <see cref="Terminate"/> Windows закрывает его не мгновенно.</summary>
    /// <returns>false, если за это время он не вышел.</returns>
    bool WaitForExit(TimeSpan timeout);

    /// <summary>Добавляет одну приостановку. Windows их считает.</summary>
    ActionResult Suspend();

    /// <summary>Снимает одну приостановку.</summary>
    ActionResult Resume();

    ActionResult SetPriority(ProcessPriority priority);

    /// <summary>Ядра задаются маской в пределах группы процессоров самого процесса.</summary>
    ActionResult SetAffinity(ulong mask);

    ActionResult SetSpeed(SpeedMode mode);

    /// <summary>null, если узнать нельзя или приоритет не из нашего списка.</summary>
    ProcessPriority? GetPriority();

    /// <summary>null, если узнать нельзя.</summary>
    AffinityInfo? GetAffinity();

    /// <summary>null, если узнать нельзя.</summary>
    SpeedMode? GetSpeed();
}

/// <param name="ProcessMask">Ядра, разрешённые процессу.</param>
/// <param name="SystemMask">Ядра, которые есть в системе.</param>
public readonly record struct AffinityInfo(ulong ProcessMask, ulong SystemMask);
