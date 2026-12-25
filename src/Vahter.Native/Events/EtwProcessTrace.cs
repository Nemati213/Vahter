using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Vahter.Native.Events;

/// <summary>Сеанс событий Windows. Отдельно от <see cref="EtwEventSource"/>, чтобы тот проверялся без прав администратора.</summary>
internal interface IProcessTrace : IDisposable
{
    /// <summary>Сколько событий Windows выбросила с начала сеанса.</summary>
    long LostEvents { get; }

    /// <summary>Отдаёт события: номер, версию и данные. Занимает поток, пока сеанс не закроют.</summary>
    void Run(Action<int, int, byte[]> onEvent);
}

internal sealed class EtwProcessTrace : IProcessTrace
{
    // Событий о процессах мало, а по умолчанию Windows отдала бы сеансу 64 МБ
    private const int BufferMB = 4;

    private readonly TraceEventSession _session;

    /// <param name="name">Сеанс с таким же именем, оставшийся после сбоя, закрывается и открывается заново.</param>
    /// <exception cref="UnauthorizedAccessException">Нет прав администратора.</exception>
    public EtwProcessTrace(string name)
    {
        _session = new TraceEventSession(name) { BufferSizeMB = BufferMB };
        try
        {
            _session.EnableProvider(KernelProcessEvents.Provider, TraceEventLevel.Informational, KernelProcessEvents.ProcessKeyword);
        }
        catch
        {
            _session.Dispose();
            throw;
        }
    }

    public long LostEvents => _session.EventsLost;

    public void Run(Action<int, int, byte[]> onEvent)
    {
        _session.Source.AllEvents += x =>
        {
            if (x.ProviderGuid == KernelProcessEvents.Provider)
                onEvent((int)x.ID, x.Version, x.EventData());
        };
        _session.Source.Process();
    }

    public void Dispose() => _session.Dispose();
}
