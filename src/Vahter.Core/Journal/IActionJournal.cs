namespace Vahter.Core.Journal;

/// <summary>Журнал действий. Можно вызывать из любого потока.</summary>
public interface IActionJournal
{
    /// <summary>Не бросает исключений: сбой диска не должен срывать действие.</summary>
    void Write(JournalEntry entry);

    /// <summary>Последние записи, свежие первыми.</summary>
    IReadOnlyList<JournalEntry> ReadRecent(int count);
}
