using Vahter.Core.History;

namespace Vahter.Core.Usage;

public enum PowerEventKind
{
    /// <summary>Начался Modern Standby: экран погас, программы ещё могут работать.</summary>
    StandbyEntered,

    /// <summary>Modern Standby кончился.</summary>
    StandbyLeft,

    /// <summary>Проснулся после гибернации, быстрого запуска или обычного сна.</summary>
    Woke,

    /// <summary>Выключился полностью.</summary>
    ShutDown,

    /// <summary>Windows загрузилась с нуля.</summary>
    Started,
}

/// <param name="Kind">Что случилось.</param>
/// <param name="AtUtc">Когда.</param>
/// <param name="SinceUtc">С какого времени длился сон, если событие само это помнит.</param>
public sealed record PowerEvent(PowerEventKind Kind, DateTime AtUtc, DateTime? SinceUtc = null);

/// <summary>Собирает из событий отрезки, когда ноутбук спал или был выключен.</summary>
public sealed class SleepTimeline
{
    private TimeSet _slept = TimeSet.Empty;

    // Сон или выключение, конца которому ещё не видно
    private DateTime? _open;

    /// <summary>События добавлять в том порядке, в каком они лежат в журнале. Повтор ничего не меняет.</summary>
    public void Add(PowerEvent powerEvent)
    {
        ArgumentNullException.ThrowIfNull(powerEvent);

        switch (powerEvent.Kind)
        {
            // Прошлый вход без выхода забываем: сколько длился тот сон, неизвестно
            case PowerEventKind.StandbyEntered:
                _open = powerEvent.AtUtc;
                break;

            case PowerEventKind.ShutDown:
                _open ??= powerEvent.AtUtc;
                break;

            // Загрузка кончает и тот сон, в котором сел аккумулятор: выхода из него в журнале не будет никогда
            case PowerEventKind.StandbyLeft or PowerEventKind.Started:
                AddRange(_open ?? powerEvent.SinceUtc, powerEvent.AtUtc);
                _open = null;
                break;

            case PowerEventKind.Woke:
                AddRange(powerEvent.SinceUtc, powerEvent.AtUtc);
                break;
        }
    }

    /// <summary>Отрезки, которые кончились после <paramref name="sinceUtc"/>. Сон, который ещё идёт, кончается сейчас.</summary>
    public IReadOnlyList<TimeRange> After(DateTime sinceUtc, DateTime nowUtc)
    {
        var all = _open is { } open ? _slept.Union(TimeSet.Of(new TimeRange(open, nowUtc))) : _slept;
        return [.. all.Ranges.Where(x => x.ToUtc > sinceUtc)];
    }

    private void AddRange(DateTime? from, DateTime to)
    {
        if (from is { } start)
            _slept = _slept.Union(TimeSet.Of(new TimeRange(start, to)));
    }
}
