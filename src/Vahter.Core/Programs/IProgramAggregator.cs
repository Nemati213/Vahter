using Vahter.Core.Tree;

namespace Vahter.Core.Programs;

public interface IProgramAggregator
{
    /// <summary>
    /// Делит дерево на программы. Каждый процесс попадает ровно в одну,
    /// поэтому сумма по программам равна сумме по процессам.
    /// </summary>
    IReadOnlyList<ProgramSummary> Aggregate(ProcessTree tree);
}
