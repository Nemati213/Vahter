namespace Vahter.Core.Suspension;

/// <summary>Что на самом деле с процессом, который заморозил Vahter.</summary>
public enum FreezeState
{
    /// <summary>Vahter его не замораживал.</summary>
    None,

    Frozen,

    /// <summary>Часть потоков работает: Windows добавила их уже после заморозки.</summary>
    Partly,

    /// <summary>Не стоит ни один поток: разморозил кто-то другой.</summary>
    ResumedOutside,
}
