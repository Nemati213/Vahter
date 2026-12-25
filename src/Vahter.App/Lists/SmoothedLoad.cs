using Vahter.Core.Tree;

namespace Vahter.App.Lists;

/// <summary>Сглаженная нагрузка. Порядок идёт по ней, чтобы строки не прыгали от каждого всплеска.</summary>
internal sealed class SmoothedLoad<TKey>
    where TKey : notnull
{
    // Вес нового значения
    private const double Weight = 0.4;

    private Dictionary<TKey, (double Cpu, double Io)> _values = [];

    public (double Cpu, double Io) this[TKey key] => _values[key];

    /// <summary>Один раз на кадр. Кого в кадре нет, тот забывается.</summary>
    public void Update(IEnumerable<(TKey Key, ProcessMetrics Metrics)> frame)
    {
        var next = new Dictionary<TKey, (double Cpu, double Io)>(_values.Count);
        foreach (var (key, metrics) in frame)
        {
            var now = (Cpu: metrics.CpuPercent, Io: metrics.IoBytesPerSecond);
            next[key] = _values.TryGetValue(key, out var old)
                ? (old.Cpu + (Weight * (now.Cpu - old.Cpu)), old.Io + (Weight * (now.Io - old.Io)))
                : now;
        }

        _values = next;
    }
}
