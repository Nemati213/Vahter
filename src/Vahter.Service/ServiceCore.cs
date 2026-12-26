using Microsoft.Extensions.Logging;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;
using Vahter.Service.Recording;
using Vahter.Service.Requests;
using Vahter.Storage;

namespace Vahter.Service;

/// <summary>Соединяет сбор истории, ответы приложению и действия. О том, что работает службой Windows, не знает.</summary>
internal static class ServiceCore
{
    /// <summary>Работает до отмены, потом всё дописывает и закрывает.</summary>
    /// <param name="settings">Настройки.</param>
    /// <param name="windows">Источники данных.</param>
    /// <param name="context">Что политике надо знать о компьютере.</param>
    /// <param name="listener">Канал.</param>
    /// <param name="time">Часы.</param>
    /// <param name="log">Журнал службы.</param>
    /// <param name="cancellationToken">Остановка службы.</param>
    public static async Task RunAsync(
        ServiceSettings settings,
        WindowsSources windows,
        ProtectionContext context,
        IServiceListener listener,
        TimeProvider time,
        ILogger log,
        CancellationToken cancellationToken)
    {
        DataFolder.Prepare(settings.DataFolder);
        var store = HistoryStore.Open(Path.Combine(settings.DataFolder, "history.db"), time);
        await using (store.ConfigureAwait(false))
        {
            if (store.State != HistoryState.Ready)
                log.NoHistory(store.State);

            var journal = new ServiceJournal(
                new JsonLinesActionJournal(Path.Combine(settings.DataFolder, "journal.jsonl"), time), store.Writer);
            var suspended = new JsonSuspendedProcessStore(Path.Combine(settings.DataFolder, "suspended.json"));
            using var actions = new ProcessActions(context, settings.ActionsEnabled, journal, suspended, time);
            var recorder = new HistoryRecorder(store, windows, time, log);
            var handler = new RequestHandler(store.Reader, recorder, actions, settings.ActionsEnabled, time);

            using var stopListening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var stopRecording = new CancellationTokenSource();
            var listening = listener.RunAsync(handler, stopListening.Token);
            var recording = recorder.RunAsync(stopRecording.Token);

            // Занятое имя канала видно уже здесь
            if (!listening.IsCompleted)
                log.Started(settings.ActionsEnabled ? "разрешены" : "выключены");

            // Одно без другого не имеет смысла. Сбор кончается последним: приложение могло только что прислать активное окно
            await Task.WhenAny(listening, recording).ConfigureAwait(false);
            await stopListening.CancelAsync().ConfigureAwait(false);
            try
            {
                await listening.ConfigureAwait(false);
            }
            finally
            {
                await stopRecording.CancelAsync().ConfigureAwait(false);
                await recording.ConfigureAwait(false);
            }
        }
    }
}
