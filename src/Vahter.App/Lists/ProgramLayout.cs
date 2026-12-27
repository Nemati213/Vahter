using System.Globalization;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.App.Lists;

/// <param name="HoldOrder">Не переставлять строки: человек сейчас целится в одну из них.</param>
public sealed record ProgramQuery(string Search, SortOrder Sort, bool HoldOrder);

/// <summary>
/// Отбирает программы и ставит их по порядку, по тем же правилам, что и дерево.
/// Работает вне потока интерфейса, из одного потока за раз.
/// </summary>
/// <param name="pathOf">Полный путь к файлу процесса.</param>
/// <param name="isEco">Включён ли программе с таким путём экономичный режим.</param>
public sealed class ProgramLayout(Func<ProcessKey, string?> pathOf, Func<ProgramSummary, string?, bool> isEco)
{
    private readonly SmoothedLoad<string> _smoothed = new();
    private Dictionary<string, int> _places = [];
    private IReadOnlyList<ProgramSummary>? _programs;
    private (SortOrder Sort, string Search) _placedBy;
    private SortOrder _sort;
    private bool _hold;

    public IReadOnlyList<ProgramData> Build(IReadOnlyList<ProgramSummary> programs, ProcessTree tree, ProgramQuery query)
    {
        _sort = query.Sort;
        _hold = query.HoldOrder && _placedBy == (query.Sort, query.Search);
        if (!ReferenceEquals(programs, _programs))
        {
            _smoothed.Update(programs.Select(program => (program.Id, program.Total)));
            _programs = programs;
        }

        var owners = FindOwners(programs, tree, query.Search);
        var found = programs
            .Select(program => new ProgramData(program, pathOf(program.Roots[0])))
            .Where(data => Matches(data, query.Search, owners))
            .Select(data => data with { IsEco = isEco(data.Program, data.Path) })
            .ToList();
        found.Sort(Compare);

        _places = found.Select((data, place) => (data.Program.Id, place)).ToDictionary(entry => entry.Id, entry => entry.place);
        _placedBy = (query.Sort, query.Search);
        return found;
    }

    private static bool Matches(ProgramData data, string search, HashSet<ProcessKey> owners) =>
        data.Program.ImageName.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (data.Path?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
        || data.Program.Roots.Any(owners.Contains);

    /// <summary>Корни программ, внутри которых есть процесс с таким PID. Сам корень тоже считается.</summary>
    private static HashSet<ProcessKey> FindOwners(IReadOnlyList<ProgramSummary> programs, ProcessTree tree, string search)
    {
        if (search.Length == 0 || !search.All(char.IsAsciiDigit))
            return [];

        var roots = programs.SelectMany(program => program.Roots).ToHashSet();
        var owners = new HashSet<ProcessKey>();
        foreach (var node in tree.All)
        {
            if (!node.Key.Pid.ToString(CultureInfo.InvariantCulture).StartsWith(search, StringComparison.Ordinal))
                continue;

            var owner = node;
            while (owner is not null && !roots.Contains(owner.Key))
                owner = owner.Parent;
            if (owner is not null)
                owners.Add(owner.Key);
        }

        return owners;
    }

    private int Compare(ProgramData a, ProgramData b)
    {
        var (first, second) = (a.Program, b.Program);
        var placeA = _places.GetValueOrDefault(first.Id, int.MaxValue);
        var placeB = _places.GetValueOrDefault(second.Id, int.MaxValue);
        if (_hold && placeA != placeB)
            return placeA.CompareTo(placeB);

        var result = _sort.Column switch
        {
            SortColumn.Cpu => _smoothed[first.Id].Cpu.CompareTo(_smoothed[second.Id].Cpu),
            SortColumn.Io => _smoothed[first.Id].Io.CompareTo(_smoothed[second.Id].Io),
            SortColumn.Resident => first.Total.WorkingSetBytes.CompareTo(second.Total.WorkingSetBytes),
            SortColumn.Committed => first.Total.PrivateBytes.CompareTo(second.Total.PrivateBytes),
            SortColumn.Count => first.ProcessCount.CompareTo(second.ProcessCount),
            SortColumn.Pid => first.Roots[0].Pid.CompareTo(second.Roots[0].Pid),
            SortColumn.Path => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase),
            _ => string.Compare(first.ImageName, second.ImageName, StringComparison.OrdinalIgnoreCase),
        };
        if (result != 0)
            return _sort.Descending ? -result : result;
        return placeA != placeB ? placeA.CompareTo(placeB) : string.CompareOrdinal(first.Id, second.Id);
    }
}
