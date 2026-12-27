using Vahter.Core.Processes;

namespace Vahter.Core.Actions;

/// <summary>
/// Единственная дверь к действиям над процессами. Каждое действие проходит через политику
/// и попадает в журнал вместе с исходом, в том числе отказ.
/// </summary>
/// <remarks>Методы синхронные и могут подождать систему: из потока интерфейса не вызывать.</remarks>
public interface IProcessController
{
    /// <param name="key">Процесс.</param>
    /// <param name="by">Кто приказал.</param>
    /// <param name="confirmed">Человек подтвердил именно это действие. Отказ подтверждением не снимается.</param>
    ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false);

    /// <summary>Считает, что войдёт в дерево и что политика не даст тронуть. Процессы не меняет.</summary>
    /// <remarks>Отказ и вопрос о корне пишет в журнал как закрытие дерева по команде человека.</remarks>
    TreePlan PlanKillTree(ProcessKey root);

    /// <summary>Закрывает корень, затем потомков, включая появившихся по ходу дела. Защищённых пропускает.</summary>
    /// <remarks>
    /// Корень отвечает в <see cref="TreeResult.Root"/> и в списке не повторяется.
    /// <paramref name="confirmed"/> снимает вопрос только о корне: потомки, о которых надо спрашивать, пропускаются.
    /// Пропущенный, который сам вышел вслед за остальными, отвечает «уже завершился».
    /// </remarks>
    TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false);

    /// <summary>
    /// Замораживает. Процесс, который Vahter уже заморозил, второй раз не трогает, а размороженный кем-то ещё замораживает снова.
    /// </summary>
    ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false);

    /// <summary>Снимает ровно столько приостановок, сколько поставил Vahter.</summary>
    ActionResult Resume(ProcessKey key, ActionInitiator by);

    ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false);

    ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false);

    ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false);
}
