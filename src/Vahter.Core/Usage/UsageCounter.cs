using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;

namespace Vahter.Core.Usage;

/// <summary>
/// Считает, сколько каждая программа была запущена и сколько её окно было активным. Можно вызывать из любого потока.
/// </summary>
/// <remarks>
/// Сам ничего не спрашивает: часы, события, сон и активное окно ему передают. Порядок такой: <see cref="Tick"/>
/// раз в секунду, события по мере прихода, раз в минуту <see cref="Take"/>. Чего счётчик не знает, того он не
/// прибавляет никуда, и в отчёте это пробел, а не ноль.
/// </remarks>
public sealed class UsageCounter
{
    /// <summary>На столько <see cref="Take"/> должен отставать от часов: запись о сне появляется не сразу.</summary>
    public static readonly TimeSpan Lag = TimeSpan.FromMinutes(2);

    /// <summary>Отсчёты разошлись сильнее: служба стояла. Без записи о сне это пробел.</summary>
    internal static readonly TimeSpan MaxTickGap = TimeSpan.FromSeconds(10);

    /// <summary>Часы ушли от настоящего времени сильнее: их перевели.</summary>
    internal static readonly TimeSpan MaxClockDrift = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Часы перевели назад: время, посчитанное в пределах этого срока, второй раз не прибавляется, счёт ждёт, пока
    /// часы его пройдут. Дольше ждать нельзя: после ошибочного 2030 года счёт стоял бы годами.
    /// </summary>
    internal static readonly TimeSpan Memory = TimeSpan.FromDays(1);

    private static readonly DateTime Never = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);

    private readonly Lock _gate = new();
    private readonly DateTime? _runUntilAtStart;
    private readonly DateTime? _sleepKnownSince;
    private readonly Dictionary<ProcessKey, Tracked> _processes = [];
    private readonly List<Focus> _focus = [];
    private (DateTime Utc, TimeSpan Interrupt)? _lastTick;

    // Время, которое ещё не отдано
    private readonly List<Pause> _pauses = [];
    private TimeSet _before = TimeSet.Empty;
    private TimeSet _watched = TimeSet.Empty;
    private TimeSet _lost = TimeSet.Empty;

    // Время, которое уже отдано, за последние сутки
    private TimeSet _counted = TimeSet.Empty;
    private TimeSet _credited = TimeSet.Empty;
    private TimeSet _focusSeen = TimeSet.Empty;
    private DateTime _doneUntil;
    private DateTime? _focusUntil;

    /// <param name="progress">Докуда досчитали в прошлый раз.</param>
    /// <param name="sleepKnownSinceUtc">
    /// Начало первого отрезка в журнале сна. Раньше него неизвестно, спал ли ноутбук, поэтому время до запуска службы
    /// считается только отсюда. null: не считается вовсе.
    /// </param>
    public UsageCounter(UsageProgress progress, DateTime? sleepKnownSinceUtc)
    {
        ArgumentNullException.ThrowIfNull(progress);

        _runUntilAtStart = progress.RunUntilUtc;
        _sleepKnownSince = sleepKnownSinceUtc;
        _focusUntil = progress.FocusUntilUtc;
        _doneUntil = progress.RunUntilUtc ?? sleepKnownSinceUtc ?? DateTime.UnixEpoch;
        if (progress.RunUntilUtc is { } run)
            _counted = TimeSet.Of(new TimeRange(run - Memory, run));
        if (progress.FocusUntilUtc is { } focus)
            _focusSeen = TimeSet.Of(new TimeRange(focus - Memory, focus));
    }

    /// <summary>С какого времени нужны отрезки сна для следующего <see cref="Take"/>.</summary>
    public DateTime SleepSinceUtc
    {
        get
        {
            lock (_gate)
                return _doneUntil;
        }
    }

    /// <summary>Служба жива. Первый вызов нужен до событий: с него начинается счёт.</summary>
    /// <param name="nowUtc">Время на часах.</param>
    /// <param name="interruptTime">QueryInterruptTime: идёт и во сне, а от перевода часов не меняется.</param>
    public void Tick(DateTime nowUtc, TimeSpan interruptTime)
    {
        lock (_gate)
        {
            if (_lastTick is not { } last)
            {
                var known = _sleepKnownSince ?? nowUtc;
                _before = TimeSet.Of(new TimeRange(_runUntilAtStart > known ? _runUntilAtStart.Value : known, nowUtc));
                GoBack(nowUtc);
            }
            else if (nowUtc < last.Utc)
            {
                GoBack(nowUtc);
            }
            else
            {
                var range = new TimeRange(last.Utc, nowUtc);
                if ((range.Duration - (interruptTime - last.Interrupt)).Duration() > MaxClockDrift)
                    _pauses.Add(new Pause(range, TimeSpan.Zero));
                else if (range.Duration > MaxTickGap)
                    _pauses.Add(new Pause(range, MaxTickGap));
                else
                    _watched = _watched.Union(TimeSet.Of(range));
            }

            _lastTick = (nowUtc, interruptTime);
        }
    }

    public void Add(ProcessEvent processEvent)
    {
        ArgumentNullException.ThrowIfNull(processEvent);

        lock (_gate)
        {
            switch (processEvent)
            {
                case ProcessStarted started:
                    Start(started);
                    break;

                // Конец может прийти раньше начала: события и снимок обгоняют друг друга
                case ProcessExited exited:
                    Find(exited.Key, exited.AtUtc).End ??= exited.AtUtc;
                    break;

                case ProcessEventsLost lost:
                    _lost = _lost.Union(TimeSet.Of(new TimeRange(lost.SinceUtc, lost.AtUtc)));
                    break;
            }
        }
    }

    /// <summary>
    /// Активное окно со слов приложения. Верить им нельзя, поэтому будущее, старое и уже учтённое отрезается,
    /// а отрезки с незнакомым процессом или процессом из чужого сеанса пропускаются.
    /// </summary>
    /// <returns>Сколько отрезков засчитано, хотя бы частью.</returns>
    public int AddFocus(IReadOnlyList<FocusInterval> intervals, int sessionId, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(intervals);

        lock (_gate)
        {
            var accepted = 0;
            var recent = TimeSet.Of(new TimeRange(nowUtc - IpcProtocol.MaxFocusAge, nowUtc));
            foreach (var interval in intervals)
            {
                Tracked? process = null;
                if (interval.Key is { } key
                    && (!_processes.TryGetValue(key, out process) || process.Program is null || process.SessionId != sessionId))
                {
                    continue;
                }

                var fresh = TimeSet.Of(new TimeRange(interval.FromUtc, interval.ToUtc)).Intersect(recent).Except(_focusSeen);
                if (fresh.End is null)
                    continue;

                accepted++;
                _focusSeen = _focusSeen.Union(fresh);
                _focus.Add(new Focus(fresh, process));
            }

            return accepted;
        }
    }

    /// <summary>Отдаёт время, которое ещё не отдавал, и больше к нему не возвращается.</summary>
    /// <param name="untilUtc">Обычно сейчас минус <see cref="Lag"/>. Когда служба завершается: сейчас.</param>
    /// <param name="sleep">
    /// Сон и выключенный ноутбук, начиная с <see cref="SleepSinceUtc"/>. Журнал не прочитался: не вызывать, а подождать.
    /// Время не пропадёт, а без сведений о сне оно посчиталось бы работой.
    /// </param>
    public UsageAddition Take(DateTime untilUtc, IReadOnlyList<TimeRange> sleep)
    {
        ArgumentNullException.ThrowIfNull(sleep);

        lock (_gate)
        {
            if (_lastTick is null)
                return new UsageAddition([], new UsageProgress(_runUntilAtStart, _focusUntil));

            var part = Count(untilUtc, sleep);
            var until = part.Until;
            var remembered = until - Memory;

            _counted = _counted.Union(part.Credited).Union(part.Away).After(remembered);
            _credited = _credited.Union(part.Credited).After(remembered);
            _focusSeen = _focusSeen.After(remembered);
            _focusUntil = part.FocusUntil;
            if (until > _doneUntil)
                _doneUntil = until;

            _before = _before.After(until);
            _watched = _watched.After(until);
            _lost = _lost.After(until);
            _pauses.RemoveAll(x => x.Range.ToUtc <= until);
            KeepFocus(x => x.After(until));
            foreach (var (key, process) in _processes)
            {
                // Приложение ещё может рассказать, что окно этого процесса было активным
                if (process.End <= until - IpcProtocol.MaxFocusAge)
                    _processes.Remove(key);
            }

            return new UsageAddition(
                part.Quarters,
                new UsageProgress(_counted.End > _doneUntil ? _counted.End : _doneUntil, _focusUntil));
        }
    }

    /// <summary>То, что ещё не отдано, вместе с последними минутами. Ничего не меняет: для ответа приложению.</summary>
    public IReadOnlyList<UsageQuarter> Peek(IReadOnlyList<TimeRange> sleep)
    {
        ArgumentNullException.ThrowIfNull(sleep);

        lock (_gate)
            return Count(Never, sleep).Quarters;
    }

    private Part Count(DateTime untilUtc, IReadOnlyList<TimeRange> sleep)
    {
        var until = _lastTick is not { } last ? _doneUntil : untilUtc < last.Utc ? untilUtc : last.Utc;

        // Пауза началась, а чем кончилась, ещё рано судить: запись о сне могла не успеть
        foreach (var pause in _pauses)
        {
            if (pause.Range.FromUtc < until && until < pause.Range.ToUtc)
                until = pause.Range.FromUtc;
        }

        var slept = TimeSet.Of(sleep);
        var explained = TimeSet.Of(_pauses.Where(x => TimeSet.Of(x.Range).Except(slept).Length <= x.Forgiven).Select(x => x.Range));
        var worked = _before.Union(_watched).Union(explained);
        var credited = worked.Before(until).Except(slept).Except(_counted);
        var away = worked.Union(TimeSet.Of(_pauses.Select(x => x.Range))).Before(until).Intersect(slept).Except(_counted);

        var table = new QuarterTable();
        table.AddRunKnown(credited.Except(_before).Except(_lost));
        table.AddAway(away);

        var programs = new Dictionary<string, UsageProgram>(StringComparer.Ordinal);
        foreach (var group in _processes.Values.Where(x => x.Program is not null).GroupBy(x => x.Program!.Key, StringComparer.Ordinal))
        {
            // Путь и имя от самого нового процесса: после обновления старая папка исчезнет
            var program = group.MaxBy(x => x.Key.CreateTime)!.Program!;
            programs.Add(group.Key, program);
            table.AddRunning(program, TimeSet.Of(group.Select(x => x.Alive)).Intersect(credited));
        }

        var focusUntil = _focusUntil;
        var history = _credited.Union(credited);
        foreach (var focus in _focus)
        {
            var time = focus.Time.Before(until);
            if (time.End is not { } end)
                continue;

            if (focusUntil is null || focusUntil < end)
                focusUntil = end;

            time = time.Intersect(history);
            if (focus.Process is { } process)
            {
                time = time.Intersect(TimeSet.Of(process.Alive));

                // Процесс закрылся давно и уже забыт, а приложение всё ещё шлёт его окно: времени тут не останется
                if (programs.TryGetValue(process.Program!.Key, out var program))
                    table.AddActive(program, time);
            }

            table.AddFocusKnown(time);
        }

        return new Part(until, table.ToList(), credited, away, focusUntil);
    }

    private void Start(ProcessStarted started)
    {
        // Один и тот же запуск может прийти дважды, и путь иногда известен только во второй раз
        var process = Find(started.Key, started.AtUtc);
        if (process.Program is not null)
            return;

        process.Program = ProgramIdentity.FromPath(started.ImagePath);
        process.SessionId = started.SessionId;

        // Отданное время не меняется, а окно не может быть активным дольше, чем программа запущена
        if (process.From < _doneUntil)
            process.From = _doneUntil;
    }

    private Tracked Find(ProcessKey key, DateTime seenUtc)
    {
        if (_processes.TryGetValue(key, out var process))
            return process;

        // Часы могли перевести назад уже после запуска
        var started = key.StartedAtUtc;
        process = new Tracked(key) { From = started < seenUtc ? started : seenUtc };
        _processes.Add(key, process);
        return process;
    }

    /// <summary>
    /// Часы показали время раньше прежнего. Неотданное после него забываем: сейчас оно пойдёт заново.
    /// Отданное помним, чтобы не прибавить второй раз.
    /// </summary>
    private void GoBack(DateTime nowUtc)
    {
        var horizon = nowUtc + Memory;
        _counted = _counted.Before(horizon);
        _focusSeen = _focusSeen.Before(horizon);
        if (_focusUntil > horizon)
            _focusUntil = nowUtc;
        if (_doneUntil > nowUtc)
            _doneUntil = nowUtc;

        _before = _before.Before(nowUtc);
        _watched = _watched.Before(nowUtc);
        _lost = _lost.Before(nowUtc);
        _credited = _credited.Before(nowUtc);
        _pauses.RemoveAll(x => x.Range.FromUtc >= nowUtc);
        for (var i = 0; i < _pauses.Count; i++)
        {
            if (_pauses[i].Range.ToUtc > nowUtc)
                _pauses[i] = _pauses[i] with { Range = _pauses[i].Range with { ToUtc = nowUtc } };
        }

        KeepFocus(x => x.Before(nowUtc));
        foreach (var process in _processes.Values)
        {
            if (process.From > nowUtc)
                process.From = nowUtc;
            if (process.End > nowUtc)
                process.End = nowUtc;
        }
    }

    private void KeepFocus(Func<TimeSet, TimeSet> cut)
    {
        for (var i = 0; i < _focus.Count; i++)
            _focus[i] = _focus[i] with { Time = cut(_focus[i].Time) };
        _focus.RemoveAll(static x => x.Time.End is null);
    }

    /// <param name="Range">Между двумя соседними отсчётами.</param>
    /// <param name="Forgiven">Сколько времени без записи о сне ещё можно считать обычной работой.</param>
    private readonly record struct Pause(TimeRange Range, TimeSpan Forgiven);

    /// <param name="Time">Когда окно было активным.</param>
    /// <param name="Process">Чьё оно. null: ничьё.</param>
    private sealed record Focus(TimeSet Time, Tracked? Process);

    private sealed record Part(
        DateTime Until,
        IReadOnlyList<UsageQuarter> Quarters,
        TimeSet Credited,
        TimeSet Away,
        DateTime? FocusUntil);

    private sealed class Tracked(ProcessKey key)
    {
        public ProcessKey Key { get; } = key;

        /// <summary>null: о процессе известно не всё, время ему не засчитывается.</summary>
        public UsageProgram? Program { get; set; }

        public int SessionId { get; set; }

        public DateTime From { get; set; }

        public DateTime? End { get; set; }

        public TimeRange Alive => new(From, End ?? Never);
    }
}
