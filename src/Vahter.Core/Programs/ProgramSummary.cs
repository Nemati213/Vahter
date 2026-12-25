using Vahter.Core.Processes;
using Vahter.Core.Tree;

namespace Vahter.Core.Programs;

/// <summary>Программа целиком: её корневые процессы вместе со всеми потомками.</summary>
public sealed record ProgramSummary
{
    /// <summary>Устойчивое имя группы между кадрами: имя файла корневого процесса в нижнем регистре.</summary>
    public required string Id { get; init; }

    public required string ImageName { get; init; }

    /// <summary>Корни группы. Самый старый стоит первым.</summary>
    public required IReadOnlyList<ProcessKey> Roots { get; init; }

    public required int ProcessCount { get; init; }

    public required ProcessMetrics Total { get; init; }
}
