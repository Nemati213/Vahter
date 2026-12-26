using Vahter.Core.Processes;

namespace Vahter.Service.Recording;

/// <summary>
/// Снимок всех процессов стоит около 20 мс процессора, поэтому второму, кто спросил в ту же секунду, достаётся готовый.
/// </summary>
/// <param name="source">Настоящий источник. Больше его никто не трогает.</param>
/// <param name="time">Часы, по которым сняты снимки.</param>
internal sealed class SharedSnapshots(IProcessSnapshotSource source, TimeProvider time) : IProcessSnapshotSource
{
    /// <summary>Старше не отдаём: нагрузка снимает раз в секунду, значит она остановилась.</summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1.5);

    private readonly Lock _gate = new();
    private ProcessSnapshot? _last;

    /// <summary>Всегда свежий: для нагрузки, ей нужен ровный шаг.</summary>
    public ProcessSnapshot Capture()
    {
        lock (_gate)
            return _last = source.Capture();
    }

    /// <summary>Для событий: им важно, кто запущен, а секунда опоздания ничего не меняет.</summary>
    public IProcessSnapshotSource Recent => new Reused(this);

    private ProcessSnapshot GetRecent()
    {
        lock (_gate)
            return _last is { } last && time.GetElapsedTime(last.Timestamp) <= MaxAge ? last : _last = source.Capture();
    }

    private sealed class Reused(SharedSnapshots owner) : IProcessSnapshotSource
    {
        public ProcessSnapshot Capture() => owner.GetRecent();
    }
}
