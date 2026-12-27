using System.Diagnostics.CodeAnalysis;
using Vahter.Core.Processes;

namespace Vahter.Core.Tree;

public sealed class ProcessTree
{
    public static readonly ProcessTree Empty = new([], new Dictionary<ProcessKey, ProcessNode>());

    private readonly IReadOnlyDictionary<ProcessKey, ProcessNode> _byKey;

    internal ProcessTree(IReadOnlyList<ProcessNode> roots, IReadOnlyDictionary<ProcessKey, ProcessNode> byKey)
    {
        Roots = roots;
        _byKey = byKey;
    }

    public IReadOnlyList<ProcessNode> Roots { get; }

    /// <summary>
    /// Загрузка всей машины, от 0 до 100. Больше суммы по процессам: в неё входят и те, кто успел завершиться между снимками.
    /// null, пока нет двух снимков подряд.
    /// </summary>
    public double? CpuPercent { get; internal init; }

    public int Count => _byKey.Count;

    public IEnumerable<ProcessNode> All => _byKey.Values;

    public bool Contains(ProcessKey key) => _byKey.ContainsKey(key);

    public bool TryGet(ProcessKey key, [MaybeNullWhen(false)] out ProcessNode node) => _byKey.TryGetValue(key, out node);
}
