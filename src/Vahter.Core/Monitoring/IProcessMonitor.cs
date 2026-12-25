using Vahter.Core.Memory;
using Vahter.Core.Programs;
using Vahter.Core.Tree;

namespace Vahter.Core.Monitoring;

/// <summary>Всё, что нужно показать за один кадр. После выдачи не меняется.</summary>
public sealed record MonitorFrame(
    DateTime CapturedAtUtc,
    ProcessTree Tree,
    IReadOnlyList<ProgramSummary> Programs,
    MemoryStatus Memory,
    MemoryPressure Pressure);

/// <summary>Раз в промежуток собирает кадр в своём потоке, не в потоке интерфейса.</summary>
public interface IProcessMonitor : IAsyncDisposable
{
    /// <summary>Приходит из фонового потока.</summary>
    event Action<MonitorFrame>? FrameReady;

    /// <summary>Сбор кадра сорвался. Следующий всё равно будет.</summary>
    event Action<Exception>? CaptureFailed;

    MonitorFrame? LastFrame { get; }

    void Start(TimeSpan interval);

    /// <summary>Меняет частоту на ходу, например когда окно свёрнуто.</summary>
    void SetInterval(TimeSpan interval);

    /// <summary>Просит кадр сейчас, не дожидаясь срока: после действия над процессом.</summary>
    void RequestRefresh();
}
