namespace Vahter.App.Lists;

public enum SortColumn
{
    None,
    Name,
    Cpu,
    Resident,
    Committed,
    Io,
    Pid,
    State,
    Path,
    Count,
}

public readonly record struct SortOrder(SortColumn Column, bool Descending)
{
    /// <summary>Второе нажатие разворачивает порядок. Новый столбец с числами начинает с самых больших.</summary>
    public SortOrder Toggle(SortColumn column) => column == Column
        ? this with { Descending = !Descending }
        : new SortOrder(column, column is not (SortColumn.Name or SortColumn.Pid or SortColumn.Path));
}
