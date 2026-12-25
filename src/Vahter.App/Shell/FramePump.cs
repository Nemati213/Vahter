using System.Windows.Threading;

namespace Vahter.App.Shell;

public interface IUiThread
{
    void Post(Action action);
}

/// <summary>Создавать в потоке интерфейса: запоминает его очередь.</summary>
public sealed class DispatcherUiThread : IUiThread
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public void Post(Action action) => _dispatcher.BeginInvoke(DispatcherPriority.DataBind, action);
}

/// <summary>
/// Готовит кадр в фоне и отдаёт в поток интерфейса только последний готовый:
/// если интерфейс занят, старые кадры выбрасываются, а не копятся в очереди.
/// </summary>
public sealed class FramePump<T>(Func<T?> build, Action<T> apply, Action failed, IUiThread ui)
    where T : class
{
    private readonly Lock _building = new();
    private int _requested;
    private T? _ready;

    public void Request()
    {
        if (Interlocked.Exchange(ref _requested, 1) == 0)
            _ = Task.Run(Build);
    }

    private void Build()
    {
        lock (_building)
        {
            Interlocked.Exchange(ref _requested, 0);
            try
            {
                if (build() is { } frame && Interlocked.Exchange(ref _ready, frame) is null)
                    ui.Post(Apply);
            }
#pragma warning disable CA1031 // Один сорванный кадр не должен молча остановить обновление
            catch (Exception)
#pragma warning restore CA1031
            {
                failed();
            }
        }
    }

    private void Apply()
    {
        if (Interlocked.Exchange(ref _ready, null) is { } frame)
            apply(frame);
    }
}
