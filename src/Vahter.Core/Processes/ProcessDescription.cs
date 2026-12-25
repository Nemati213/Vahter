namespace Vahter.Core.Processes;

/// <summary>Сведения для показа. Не меняются за жизнь процесса, поэтому кэшируются по ProcessKey.</summary>
public sealed record ProcessDescription
{
    public static readonly ProcessDescription Unknown = new();

    public string? ImagePath { get; init; }

    /// <summary>Описание из ресурсов файла, например «Google Chrome».</summary>
    public string? ProductDescription { get; init; }

    public string? CompanyName { get; init; }
}
