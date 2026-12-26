using System.Collections.Concurrent;
using System.Diagnostics;
using Vahter.App.Shell;

namespace Vahter.App.Tests;

/// <summary>Поток интерфейса это сам тест: ответы ждут, пока он их не заберёт.</summary>
internal sealed class QueuedUi : IUiThread
{
    private readonly ConcurrentQueue<Action> _actions = [];

    public bool IsIdle => _actions.IsEmpty;

    public void Post(Action action) => _actions.Enqueue(action);

    public void RunUntil(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Модель не дождалась ответа");
            if (_actions.TryDequeue(out var action))
                action();
            else
                Thread.Sleep(1);
        }
    }
}
