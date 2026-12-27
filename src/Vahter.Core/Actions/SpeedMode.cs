namespace Vahter.Core.Actions;

/// <summary>Сколько энергии Windows тратит на процесс. Детям, которых он запустит, режим не достаётся.</summary>
public enum SpeedMode
{
    /// <summary>Решает Windows. Так у всех, пока никто не вмешался.</summary>
    Auto,

    /// <summary>Экономичный: медленные ядра и низкая частота.</summary>
    Eco,

    /// <summary>Программа сама попросила не замедлять её.</summary>
    Full,
}
