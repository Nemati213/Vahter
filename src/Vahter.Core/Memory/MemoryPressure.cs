using Vahter.Core.Programs;

namespace Vahter.Core.Memory;

public enum PressureLevel
{
    Normal,
    Low,
    Critical,
}

public enum MemoryShortage
{
    None,

    /// <summary>Мало свободной оперативки: компьютер тормозит.</summary>
    Physical,

    /// <summary>Подходит предел выделения: программы начнут падать.</summary>
    Commit,
}

/// <param name="Physical">Уровень по свободной оперативке.</param>
/// <param name="Commit">Уровень по пределу выделения.</param>
/// <param name="Culprits">Программы, которые больше всех занимают то, чего не хватает (<see cref="Main"/>), по убыванию.</param>
public sealed record MemoryPressure(PressureLevel Physical, PressureLevel Commit, IReadOnlyList<MemoryCulprit> Culprits)
{
    public static readonly MemoryPressure None = new(PressureLevel.Normal, PressureLevel.Normal, []);

    /// <summary>Самый тяжёлый из двух уровней.</summary>
    public PressureLevel Level => Physical > Commit ? Physical : Commit;

    /// <summary>Чего не хватает сильнее. При равных уровнях это предел выделения: от него программы падают, а не тормозят.</summary>
    public MemoryShortage Main => Level == PressureLevel.Normal ? MemoryShortage.None
        : Physical > Commit ? MemoryShortage.Physical
        : MemoryShortage.Commit;
}

/// <param name="Program">Программа.</param>
/// <param name="Bytes">Выделенная память, если сильнее не хватает предела выделения, иначе память в оперативке.</param>
public sealed record MemoryCulprit(ProgramSummary Program, long Bytes);

/// <summary>Помнит прошлый уровень, чтобы предупреждение не мигало на границе.</summary>
public interface IMemoryPressureEvaluator
{
    MemoryPressure Evaluate(MemoryStatus status, IReadOnlyList<ProgramSummary> programs);
}
