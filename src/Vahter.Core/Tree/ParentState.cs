namespace Vahter.Core.Tree;

public enum ParentState
{
    /// <summary>Родителя не было (PID родителя равен нулю).</summary>
    None,

    /// <summary>Настоящий родитель жив: создан не позже ребёнка.</summary>
    Alive,

    /// <summary>Родитель завершён, даже если его PID уже занят другим процессом.</summary>
    Exited,
}
