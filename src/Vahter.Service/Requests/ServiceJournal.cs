using Vahter.Core.History;
using Vahter.Core.Journal;

namespace Vahter.Service.Requests;

/// <summary>
/// Журнал действий службы: файл и история. Файл главный: он есть, даже если история не открылась, а без записи
/// ни одно действие остаться не должно.
/// </summary>
internal sealed class ServiceJournal(IActionJournal file, IHistoryWriter history) : IActionJournal
{
    public void Write(JournalEntry entry)
    {
        file.Write(entry);

        // Не ждём: занятый файл истории задержал бы ответ на действие до пяти секунд
        _ = history.RecordActionAsync(entry, CancellationToken.None);
    }

    public IReadOnlyList<JournalEntry> ReadRecent(int count) => file.ReadRecent(count);
}
