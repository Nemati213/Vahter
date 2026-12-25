using Vahter.Core.Processes;

namespace Vahter.Core.Tree;

/// <summary>Процесс на своём месте в дереве. После сборки дерева не меняется.</summary>
public sealed class ProcessNode
{
    private readonly List<ProcessNode> _children = [];

    internal ProcessNode(ProcessSample sample, ProcessMetrics own)
    {
        Sample = sample;
        Own = own;
        Subtree = own;
        SubtreeCount = 1;
    }

    public ProcessSample Sample { get; }

    public ProcessKey Key => Sample.Key;

    public ProcessNode? Parent { get; private set; }

    public ParentState ParentState { get; internal set; }

    public IReadOnlyList<ProcessNode> Children => _children;

    /// <summary>Показатели самого процесса.</summary>
    public ProcessMetrics Own { get; }

    /// <summary>Сумма по процессу и всем его потомкам.</summary>
    public ProcessMetrics Subtree { get; internal set; }

    /// <summary>Число процессов в поддереве вместе с самим процессом.</summary>
    public int SubtreeCount { get; internal set; }

    internal void Attach(ProcessNode child)
    {
        child.Parent = this;
        child.ParentState = ParentState.Alive;
        _children.Add(child);
    }
}
