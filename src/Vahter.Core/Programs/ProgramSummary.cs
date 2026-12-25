using Vahter.Core.Processes;
using Vahter.Core.Tree;

namespace Vahter.Core.Programs;

/// <summary>Программа целиком: её корневые процессы вместе со всеми потомками.</summary>
public sealed record ProgramSummary
{
    /// <summary>Ключ группы: не повторяется в кадре и не меняется между кадрами. Не разбирать и не показывать.</summary>
    public required string Id { get; init; }

    /// <summary>Имя файла для показа. У разных программ может совпадать.</summary>
    public required string ImageName { get; init; }

    /// <summary>Корни группы. Самый старый стоит первым.</summary>
    public required IReadOnlyList<ProcessKey> Roots { get; init; }

    public required int ProcessCount { get; init; }

    public required ProcessMetrics Total { get; init; }
}
