using Vahter.Core.Programs;

namespace Vahter.Core.Memory;

public enum PressureLevel
{
    Normal,
    Low,
    Critical,
}

[Flags]
public enum MemoryShortage
{
    None = 0,

    /// <summary>Мало свободной оперативки: компьютер тормозит.</summary>
    Physical = 1,

    /// <summary>Подходит предел выделения: программы начнут падать.</summary>
    Commit = 2,
}

/// <param name="Level">Самый тяжёлый из двух уровней.</param>
/// <param name="Shortage">Чего именно не хватает.</param>
/// <param name="Culprits">Программы, которые занимают больше всех, по убыванию.</param>
public sealed record MemoryPressure(PressureLevel Level, MemoryShortage Shortage, IReadOnlyList<MemoryCulprit> Culprits)
{
    public static readonly MemoryPressure None = new(PressureLevel.Normal, MemoryShortage.None, []);
}

/// <param name="Program">Программа.</param>
/// <param name="Bytes">Выделенная память, если подходит предел выделения, иначе память в оперативке.</param>
public sealed record MemoryCulprit(ProgramSummary Program, long Bytes);

/// <summary>Помнит прошлый уровень, чтобы предупреждение не мигало на границе.</summary>
public interface IMemoryPressureEvaluator
{
    MemoryPressure Evaluate(MemoryStatus status, IReadOnlyList<ProgramSummary> programs);
}
