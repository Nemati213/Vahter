using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Actions;

/// <summary>Что станет с деревом: показать человеку до того, как он согласится.</summary>
/// <param name="Root">Корень дерева.</param>
/// <param name="RootVerdict">Решение о самом корне. Отказ значит, что не закроется ничего.</param>
/// <param name="Items">Только потомки, корня здесь нет. Всего закроется: корень и разрешённые потомки.</param>
public sealed record TreePlan(ProcessKey Root, ProtectionVerdict RootVerdict, IReadOnlyList<TreePlanItem> Items);

public sealed record TreePlanItem(ProcessKey Key, string ImageName, ProtectionVerdict Verdict);

/// <summary>Чем кончилось закрытие дерева, по каждому процессу.</summary>
/// <param name="Root">Исход для корня. Не закрылся он, не тронут и остальные.</param>
/// <param name="Items">Только потомки, корня здесь нет.</param>
public sealed record TreeResult(ActionResult Root, IReadOnlyList<TreeResultItem> Items);

public sealed record TreeResultItem(ProcessKey Key, string ImageName, ActionResult Result);
