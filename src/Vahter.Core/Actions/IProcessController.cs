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

    /// <summary>Считает, что войдёт в дерево и что политика не даст тронуть. Ничего не меняет.</summary>
    TreePlan PlanKillTree(ProcessKey root);

    /// <summary>Закрывает корень, затем потомков, включая появившихся по ходу дела. Защищённых пропускает.</summary>
    /// <remarks>
    /// Корень отвечает в <see cref="TreeResult.Root"/> и в списке не повторяется.
    /// <paramref name="confirmed"/> снимает вопрос только о корне: потомки, о которых надо спрашивать, пропускаются.
    /// </remarks>
    TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false);

    /// <summary>Замораживает. Уже замороженный «Вахтером» процесс второй раз не трогает.</summary>
    ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false);

    /// <summary>Снимает ровно столько приостановок, сколько поставил «Вахтер».</summary>
    ActionResult Resume(ProcessKey key, ActionInitiator by);

    ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false);

    ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false);
}
