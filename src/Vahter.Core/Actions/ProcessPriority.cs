namespace Vahter.Core.Actions;

/// <summary>Приоритеты, которые можно назначить. «Реального времени» нет намеренно: он вешает систему.</summary>
public enum ProcessPriority
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
}
