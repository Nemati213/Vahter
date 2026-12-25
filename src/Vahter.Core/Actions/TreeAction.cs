using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Actions;

/// <summary>Что станет с деревом: показать человеку до того, как он согласится.</summary>
public sealed record TreePlan(ProcessKey Root, ProtectionVerdict RootVerdict, IReadOnlyList<TreePlanItem> Items);

public sealed record TreePlanItem(ProcessKey Key, string ImageName, ProtectionVerdict Verdict);

/// <summary>Чем кончилось закрытие дерева, по каждому процессу.</summary>
public sealed record TreeResult(ActionResult Root, IReadOnlyList<TreeResultItem> Items);

public sealed record TreeResultItem(ProcessKey Key, string ImageName, ActionResult Result);
