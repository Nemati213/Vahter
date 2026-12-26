namespace Vahter.Core.Processes;

/// <summary>
/// Что известно о процессе для решения, можно ли его трогать.
/// null значит «узнать не удалось», а не «нет».
/// </summary>
public sealed record ProcessFacts
{
    public required ProcessKey Key { get; init; }

    public required string ImageName { get; init; }

    /// <summary>Полный путь к файлу в виде C:\...</summary>
    public string? ImagePath { get; init; }

    /// <summary>Признак критического процесса: его завершение роняет Windows.</summary>
    public bool? IsCritical { get; init; }

    /// <summary>Защищённый процесс (PPL).</summary>
    public bool? IsProtected { get; init; }

    public int? SessionId { get; init; }

    /// <summary>Хозяин процесса обычная учётная запись, а не сама Windows. null, если узнать не дали.</summary>
    public bool? IsOwnedByUser { get; init; }
}
