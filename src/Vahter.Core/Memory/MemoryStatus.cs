namespace Vahter.Core.Memory;

/// <summary>Память всей машины, в байтах.</summary>
/// <param name="TotalPhysical">Оперативка.</param>
/// <param name="AvailablePhysical">Свободная оперативка.</param>
/// <param name="CommitTotal">Уже выделено всеми процессами.</param>
/// <param name="CommitLimit">Предел выделения: оперативка плюс файл подкачки.</param>
public readonly record struct MemoryStatus(long TotalPhysical, long AvailablePhysical, long CommitTotal, long CommitLimit)
{
    public long CommitAvailable => Math.Max(0, CommitLimit - CommitTotal);
}

public interface IMemoryStatusSource
{
    MemoryStatus Read();
}
