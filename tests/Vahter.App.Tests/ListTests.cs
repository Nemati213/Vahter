using System.Collections.Specialized;
using Vahter.App.Lists;
using Vahter.Core.Processes;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;

namespace Vahter.App.Tests;

public sealed class ListTests
{
    private static readonly ProcessTree Sample = Tree.Of(
        (10, 0, "explorer.exe", 10), (20, 10, "chrome.exe", 100), (21, 20, "gpu.exe", 300), (30, 10, "game.exe", 200), (40, 9, "lost.exe", 5));

    private static readonly TreeQuery ByName = TreeQuery.Default with { Sort = new SortOrder(SortColumn.Name, Descending: false) };

    [Fact]
    public void Merge_matches_any_target_and_keeps_row_instances()
    {
        var random = new Random(7);
        var rows = new MergedRows<ProcessKey, RowData, ProcessRow>(data => data.Key, key => new ProcessRow(key, new NoIcons()));
        rows.Rows.CollectionChanged += (_, e) => Assert.NotEqual(NotifyCollectionChangedAction.Reset, e.Action);
        Dictionary<ProcessKey, ProcessRow> before = [];
        for (var step = 0; step < 3000; step++)
        {
            var target = Enumerable.Range(1, 14).Where(_ => random.Next(3) > 0).OrderBy(_ => random.Next()).Select(Row).ToList();
            rows.Apply(target);

            Assert.Equal(target.Select(data => data.Key), rows.Rows.Select(row => row.Key));
            Assert.All(rows.Rows, row => Assert.True(!before.TryGetValue(row.Key, out var old) || ReferenceEquals(old, row)));
            before = rows.Rows.ToDictionary(row => row.Key);
        }
    }

    [Fact]
    public void Row_is_silent_when_the_text_is_the_same()
    {
        var row = new ProcessRow(Tree.Key(1), new NoIcons());
        row.Update(Row(1));
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.Update(Row(1) with { Metrics = new ProcessMetrics(0.01, 0, 1048577, 1048577, true) });
        Assert.Empty(changed);

        row.Update(Row(1) with { Metrics = new ProcessMetrics(0.01, 0, 1048577, 9048577, true) });
        Assert.Equal([nameof(ProcessRow.ResidentText)], changed);
    }

    [Fact]
    public void Folded_branch_shows_its_sum_and_expanded_one_only_its_own()
    {
        var layout = Layout();
        var folded = layout.Build(Sample, ByName);
        Assert.Equal(["explorer.exe", "lost.exe"], folded.Select(row => row.Name));
        Assert.Equal(610 * 1048576L, folded[0].Metrics.WorkingSetBytes);
        Assert.Equal("Родитель завершён", folded[1].State);

        var expanded = layout.Build(Sample, ByName with { Expanded = [Tree.Key(10)] });
        Assert.Equal([10, 20, 30, 40], expanded.Select(row => row.Key.Pid));
        Assert.Equal([0, 1, 1, 0], expanded.Select(row => row.Level));
        Assert.Equal(10 * 1048576L, expanded[0].Metrics.WorkingSetBytes);
    }

    [Theory]
    [InlineData(FreezeState.Frozen, 9, 9, "Заморожен", true)]
    [InlineData(FreezeState.Partly, 9, 10, "Заморожен частично", true)]
    // Размораживать нечего, поэтому кнопка снова «Заморозить»
    [InlineData(FreezeState.ResumedOutside, 0, 9, "Разморожен извне", false)]
    [InlineData(FreezeState.None, 9, 9, "Приостановлен", false)]
    // Несколько стоящих потоков бывает и у обычных программ
    [InlineData(FreezeState.None, 9, 10, "", false)]
    public void Row_says_what_is_really_with_the_frozen_process(FreezeState freeze, int suspended, int threads, string expected, bool canResume)
    {
        var tree = Tree.Of(new ProcessSample
        {
            Key = Tree.Key(10),
            ParentPid = 0,
            ImageName = "app.exe",
            ThreadCount = threads,
            SuspendedThreadCount = suspended,
            IsSuspended = suspended == threads,
        });

        var data = Assert.Single(new ProcessTreeLayout(_ => null, _ => freeze).Build(tree, ByName));
        var row = new ProcessRow(data.Key, new NoIcons());
        row.Update(data);

        Assert.Equal(expected, row.StateText);
        Assert.Equal(canResume, row.IsFrozen);
    }

    [Fact]
    public void Sorting_stays_inside_the_parent_and_can_be_held()
    {
        var layout = Layout();
        var query = ByName with { Expanded = [Tree.Key(10)], Sort = new SortOrder(SortColumn.Resident, Descending: true) };
        Assert.Equal([10, 20, 30, 40], layout.Build(Sample, query).Select(row => row.Key.Pid));

        var next = Tree.Of((10, 0, "explorer.exe", 10), (20, 10, "chrome.exe", 1), (30, 10, "game.exe", 200), (40, 9, "lost.exe", 900));
        Assert.Equal([10, 20, 30, 40], layout.Build(next, query with { HoldOrder = true }).Select(row => row.Key.Pid));
        Assert.Equal([40, 10, 30, 20], layout.Build(next, query).Select(row => row.Key.Pid));
    }

    [Theory]
    [InlineData("GPU")]
    [InlineData("21")]
    [InlineData(@"apps\21")]
    public void Search_shows_the_match_with_its_ancestors(string text)
    {
        var rows = Layout().Build(Sample, ByName with { Search = text });

        Assert.Equal([10, 20, 21], rows.Select(row => row.Key.Pid));
        Assert.Equal([true, true, false], rows.Select(row => row.IsContext));
    }

    [Fact]
    public void Numbers_are_russian_and_unknown_speed_is_a_dash()
    {
        Assert.Equal("92,1 МБ", Format.Bytes((long)(92.1 * 1048576)));
        Assert.Equal("1,4 ГБ", Format.Bytes((long)(1.4 * 1073741824)));
        Assert.Equal("0,3%", Format.Cpu(new ProcessMetrics(0.3, 0, 0, 0, true)));
        Assert.Equal("205 КБ/с", Format.Speed(new ProcessMetrics(0, 0.2 * 1048576, 0, 0, true)));
        Assert.Equal("2,5 МБ/с", Format.Speed(new ProcessMetrics(0, 2.5 * 1048576, 0, 0, true)));
        Assert.Equal("—", Format.Cpu(default));
        Assert.Equal("—", Format.Speed(default));
        Assert.Equal("1 процесс", Format.Processes(1));
        Assert.Equal("3 процесса", Format.Processes(3));
        Assert.Equal("12 процессов", Format.Processes(12));
        Assert.Equal("21 процесс", Format.Processes(21));
    }

    private static ProcessTreeLayout Layout() => new(key => $@"C:\Apps\{key.Pid}", _ => FreezeState.None);

    private static RowData Row(int pid) =>
        new(Tree.Key(pid), "a.exe", 0, 0, false, false, FreezeState.None, new ProcessMetrics(0, 0, 1048576, 1048576, true), "", null);
}
