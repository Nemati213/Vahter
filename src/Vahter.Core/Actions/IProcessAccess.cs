using Vahter.Core.Processes;

namespace Vahter.Core.Actions;

public interface IProcessAccess
{
    /// <summary>
    /// Открывает процесс и сверяет время создания. Возвращает null, если процесса уже нет
    /// или его PID достался другому. Если Windows не дала прав, возвращает объект,
    /// у которого любое действие отвечает <see cref="ActionResult.AccessDenied"/>.
    /// </summary>
    IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights);
}
