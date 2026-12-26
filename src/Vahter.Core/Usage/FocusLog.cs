using Vahter.Core.Ipc;
using Vahter.Core.Processes;

namespace Vahter.Core.Usage;

/// <summary>
/// Собирает наблюдения за активным окном в отрезки и держит их, пока служба не примет, но не дольше
/// <see cref="IpcProtocol.MaxFocusAge"/>. Можно вызывать из любого потока.
/// </summary>
public sealed class FocusLog
{
    /// <summary>Наблюдения разошлись сильнее: ноутбук спал или всё зависло, и что было между ними, неизвестно.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(15);

    private readonly Lock _gate = new();
    private readonly List<FocusInterval> _intervals = [];
    private (FocusSample Sample, DateTime Utc)? _last;

    public void Observe(FocusSample sample, DateTime nowUtc)
    {
        lock (_gate)
        {
            if (_last is { } last)
            {
                if (nowUtc < last.Utc)
                    CutAfter(nowUtc);
                else if (nowUtc - last.Utc <= MaxGap && last.Sample.State != FocusState.Unknown)
                    Append(last.Utc, nowUtc, last.Sample.State == FocusState.Program ? last.Sample.Key : null);
            }

            _last = (sample, nowUtc);
            _intervals.RemoveAll(x => x.ToUtc <= nowUtc - IpcProtocol.MaxFocusAge);
        }
    }

    /// <summary>Самые старые отрезки, не больше одного запроса.</summary>
    public IReadOnlyList<FocusInterval> Pending()
    {
        lock (_gate)
            return [.. _intervals.Take(IpcProtocol.MaxFocusIntervals)];
    }

    /// <summary>Всё до этого времени служба уже знает.</summary>
    public void Forget(DateTime untilUtc)
    {
        lock (_gate)
        {
            _intervals.RemoveAll(x => x.ToUtc <= untilUtc);

            // Пока запрос был в пути, последний отрезок мог вырасти
            if (_intervals.Count > 0 && _intervals[0].FromUtc < untilUtc)
                _intervals[0] = _intervals[0] with { FromUtc = untilUtc };
        }
    }

    private void Append(DateTime from, DateTime to, ProcessKey? key)
    {
        if (from == to)
            return;

        if (_intervals.Count > 0 && _intervals[^1].ToUtc == from && _intervals[^1].Key == key)
            _intervals[^1] = _intervals[^1] with { ToUtc = to };
        else
            _intervals.Add(new FocusInterval(from, to, key));
    }

    /// <summary>Часы перевели назад. Отрезки из будущего нарушили бы порядок, и служба отклонила бы весь запрос.</summary>
    private void CutAfter(DateTime utc)
    {
        _intervals.RemoveAll(x => x.FromUtc >= utc);
        if (_intervals.Count > 0 && _intervals[^1].ToUtc > utc)
            _intervals[^1] = _intervals[^1] with { ToUtc = utc };
    }
}
