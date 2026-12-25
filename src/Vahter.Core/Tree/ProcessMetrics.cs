namespace Vahter.Core.Tree;

/// <summary>Показатели процесса или суммы по группе за последний промежуток.</summary>
/// <param name="CpuPercent">Доля всей машины, от 0 до 100.</param>
/// <param name="IoBytesPerSecond">Чтение и запись всех видов, включая сеть и каналы.</param>
/// <param name="PrivateBytes">Выделенная память.</param>
/// <param name="WorkingSetBytes">Память в оперативке. В сумме по группе общие страницы считаются несколько раз.</param>
/// <param name="HasRates">false, пока нет двух снимков подряд: скорости ещё неизвестны, а не равны нулю.</param>
public readonly record struct ProcessMetrics(
    double CpuPercent,
    double IoBytesPerSecond,
    long PrivateBytes,
    long WorkingSetBytes,
    bool HasRates)
{
    public static ProcessMetrics operator +(ProcessMetrics a, ProcessMetrics b) => a.Add(b);

    /// <summary>Скорости суммы известны, если известны хотя бы у одного слагаемого.</summary>
    public ProcessMetrics Add(ProcessMetrics other) => new(
        CpuPercent + other.CpuPercent,
        IoBytesPerSecond + other.IoBytesPerSecond,
        PrivateBytes + other.PrivateBytes,
        WorkingSetBytes + other.WorkingSetBytes,
        HasRates || other.HasRates);
}
