using System.Collections.Immutable;
using System.Globalization;
using Vahter.App.Resources;
using Vahter.Core.Processes;
using Vahter.Core.Tree;

namespace Vahter.App.Lists;

/// <summary>Одна видимая строка дерева, уже на своём месте.</summary>
/// <param name="IsContext">Строка показана только ради найденного потомка.</param>
/// <param name="Metrics">У свёрнутой ветки сумма по ней, иначе показатели самого процесса.</param>
public sealed record RowData(
    ProcessKey Key,
    string Name,
    int Level,
    int Descendants,
    bool IsExpanded,
    bool IsContext,
    bool IsFrozen,
    ProcessMetrics Metrics,
    string State,
    string? Path);

/// <param name="HoldOrder">Не переставлять строки: человек сейчас целится в одну из них.</param>
public sealed record TreeQuery(string Search, SortOrder Sort, ImmutableHashSet<ProcessKey> Expanded, bool HoldOrder)
{
    public static readonly TreeQuery Default = new("", new SortOrder(SortColumn.Resident, Descending: true), [], HoldOrder: false);
}

/// <summary>
/// Превращает дерево в плоский список видимых строк: раскрытие, поиск, порядок.
/// Работает вне потока интерфейса, из одного потока за раз.
/// </summary>
public sealed class ProcessTreeLayout(Func<ProcessKey, string?> pathOf, Func<ProcessKey, bool> isFrozenByUs)
{
    // Вес нового значения. Порядок идёт по сглаженному, чтобы строки не прыгали от каждого всплеска
    private const double Smoothing = 0.4;

    private Dictionary<ProcessKey, (double Cpu, double Io)> _smoothed = [];
    private Dictionary<ProcessKey, int> _places = [];
    private readonly HashSet<ProcessKey> _found = [];
    private ProcessTree? _tree;
    private (SortOrder Sort, string Search) _placedBy;
    private TreeQuery _query = TreeQuery.Default;
    private bool _hold;

    public IReadOnlyList<RowData> Build(ProcessTree tree, TreeQuery query)
    {
        _query = query;
        _hold = query.HoldOrder && _placedBy == (query.Sort, query.Search);
        if (!ReferenceEquals(tree, _tree))
        {
            Smooth(tree);
            _tree = tree;
        }

        _found.Clear();
        if (query.Search.Length > 0)
        {
            foreach (var root in tree.Roots)
                MarkFound(root);
        }

        var rows = new List<RowData>(tree.Count);
        var places = new Dictionary<ProcessKey, int>(tree.Count);
        Append(tree.Roots, 0, rows, places);
        _places = places;
        _placedBy = (query.Sort, query.Search);
        return rows;
    }

    private void Smooth(ProcessTree tree)
    {
        var next = new Dictionary<ProcessKey, (double Cpu, double Io)>(tree.Count);
        foreach (var node in tree.All)
        {
            var now = (Cpu: node.Subtree.CpuPercent, Io: node.Subtree.IoBytesPerSecond);
            next[node.Key] = _smoothed.TryGetValue(node.Key, out var old)
                ? (old.Cpu + (Smoothing * (now.Cpu - old.Cpu)), old.Io + (Smoothing * (now.Io - old.Io)))
                : now;
        }

        _smoothed = next;
    }

    /// <summary>Отмечает найденные процессы и всех их предков.</summary>
    private bool MarkFound(ProcessNode node)
    {
        var found = Matches(node);
        foreach (var child in node.Children)
            found |= MarkFound(child);

        if (found)
            _found.Add(node.Key);
        return found;
    }

    private bool Matches(ProcessNode node) =>
        node.Sample.ImageName.Contains(_query.Search, StringComparison.OrdinalIgnoreCase)
        || node.Key.Pid.ToString(CultureInfo.InvariantCulture).StartsWith(_query.Search, StringComparison.Ordinal)
        || (pathOf(node.Key)?.Contains(_query.Search, StringComparison.OrdinalIgnoreCase) ?? false);

    private void Append(IReadOnlyList<ProcessNode> siblings, int level, List<RowData> rows, Dictionary<ProcessKey, int> places)
    {
        var searching = _query.Search.Length > 0;
        var ordered = siblings.Where(node => !searching || _found.Contains(node.Key)).ToList();
        ordered.Sort(Compare);

        foreach (var node in ordered)
        {
            var expanded = node.Children.Count > 0
                && (searching ? node.Children.Any(child => _found.Contains(child.Key)) : _query.Expanded.Contains(node.Key));

            places[node.Key] = rows.Count;
            rows.Add(new RowData(
                node.Key,
                node.Sample.ImageName,
                level,
                node.SubtreeCount - 1,
                expanded,
                searching && !Matches(node),
                isFrozenByUs(node.Key),
                expanded ? node.Own : node.Subtree,
                StateOf(node),
                pathOf(node.Key)));

            if (expanded)
                Append(node.Children, level + 1, rows, places);
        }
    }

    private int Compare(ProcessNode a, ProcessNode b)
    {
        var placeA = _places.GetValueOrDefault(a.Key, int.MaxValue);
        var placeB = _places.GetValueOrDefault(b.Key, int.MaxValue);
        if (_hold && placeA != placeB)
            return placeA.CompareTo(placeB);

        var result = _query.Sort.Column switch
        {
            SortColumn.Cpu => _smoothed[a.Key].Cpu.CompareTo(_smoothed[b.Key].Cpu),
            SortColumn.Io => _smoothed[a.Key].Io.CompareTo(_smoothed[b.Key].Io),
            SortColumn.Resident => a.Subtree.WorkingSetBytes.CompareTo(b.Subtree.WorkingSetBytes),
            SortColumn.Committed => a.Subtree.PrivateBytes.CompareTo(b.Subtree.PrivateBytes),
            SortColumn.Pid => a.Key.Pid.CompareTo(b.Key.Pid),
            SortColumn.State => string.CompareOrdinal(StateOf(a), StateOf(b)),
            SortColumn.Path => string.Compare(pathOf(a.Key), pathOf(b.Key), StringComparison.OrdinalIgnoreCase),
            _ => string.Compare(a.Sample.ImageName, b.Sample.ImageName, StringComparison.OrdinalIgnoreCase),
        };
        if (result != 0)
            return _query.Sort.Descending ? -result : result;
        if (placeA != placeB)
            return placeA.CompareTo(placeB);

        result = a.Key.Pid.CompareTo(b.Key.Pid);
        return result != 0 ? result : a.Key.CreateTime.CompareTo(b.Key.CreateTime);
    }

    private string StateOf(ProcessNode node)
    {
        var state = isFrozenByUs(node.Key) ? Strings.StateFrozen
            : node.Sample.IsSuspended ? Strings.StateSuspended
            : "";
        if (node.ParentState != ParentState.Exited)
            return state;
        return state.Length == 0 ? Strings.StateOrphan : $"{state}, {Strings.StateOrphan}";
    }
}
