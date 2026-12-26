namespace Vahter.Native.Pipes;

/// <summary>Сколько запросов можно принять: запас тратится по одному и пополняется со временем.</summary>
internal sealed class RequestRate(int perSecond, int burst, TimeProvider time)
{
    private readonly Lock _gate = new();
    private double _left = burst;
    private long _countedAt = time.GetTimestamp();

    public bool TryTake()
    {
        lock (_gate)
        {
            var now = time.GetTimestamp();
            _left = Math.Min(burst, _left + (time.GetElapsedTime(_countedAt, now).TotalSeconds * perSecond));
            _countedAt = now;
            if (_left < 1)
                return false;

            _left--;
            return true;
        }
    }
}
