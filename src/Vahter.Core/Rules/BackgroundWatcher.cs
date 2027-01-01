using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Правило <see cref="BackgroundRule"/>: следит за загрузкой и решает, какую работу пора притормозить и когда вернуть как было.
/// Без разрешения человека (<see cref="RuleSet.IsSlowingOn"/>) только записывает это и никого не трогает.
/// </summary>
public sealed class BackgroundWatcher : IDisposable
{
    // Окно на экране: кадр раз в секунду, у часов: раз в пять. Загрузка за секунду слишком дёргается, поэтому считаем среднюю
    private static readonly TimeSpan MinStep = TimeSpan.FromSeconds(4.5);

    private readonly IProcessMonitor _monitor;
    private readonly IFocusSource _focus;
    private readonly IProcessDescriber _describer;
    private readonly IRuleStore _rules;
    private readonly IRuleLog _log;
    private readonly SlowForecaster _forecaster;
    private readonly SlowKeeper _keeper;
    private readonly TimeProvider _time;

    // Пишет поток, который следит за окнами. Обёртка в object, чтобы подменять целиком
    private volatile object _lastFocus = FocusSample.Unknown;

    // Есть ли приторможенные: чтобы тот же поток не ждал замка
    private volatile bool _hasSlowed;

    // Кадр и закрытие Vahter приходят из разных потоков. Дальше всё под этим замком
    private readonly Lock _gate = new();
    private bool _isDisposed;
    private bool _isActing;
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private long? _frameAt;
    private long _stepAt;
    private double _load;
    private long? _busySince;
    private long? _calmSince;
    private bool _isBusy;

    /// <remarks>За активным окном начинает следить приложение. Пока не начало, оно неизвестно.</remarks>
    public BackgroundWatcher(
        IProcessMonitor monitor,
        IFocusSource focus,
        IProcessDescriber describer,
        IRuleStore rules,
        IRuleLog log,
        SlowForecaster forecaster,
        SlowKeeper keeper,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        ArgumentNullException.ThrowIfNull(focus);

        _monitor = monitor;
        _focus = focus;
        _describer = describer;
        _rules = rules;
        _log = log;
        _forecaster = forecaster;
        _keeper = keeper;
        _time = time;
        _focus.Observed += OnFocus;
        _monitor.FrameReady += OnFrame;
    }

    /// <summary>Появилась запись. Приходит из фонового потока.</summary>
    public event Action<RuleTrigger>? Recorded;

    /// <summary>Возвращает приоритет всем, кому его понизили: после Vahter это сделать некому.</summary>
    public void Dispose()
    {
        _monitor.FrameReady -= OnFrame;
        _focus.Observed -= OnFocus;
        lock (_gate)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            if (_isActing)
                EndAll(SlowEnd.VahterClosed, _time.GetUtcNow().UtcDateTime, _time.GetTimestamp());
            _keeper.ReturnAll();
        }
    }

    private void OnFocus(FocusSample sample)
    {
        var before = (FocusSample)_lastFocus;
        _lastFocus = sample;

        // Открыть могли приторможенную программу, а до следующего кадра бывает пять секунд
        if (_hasSlowed && sample != before)
            _monitor.RequestRefresh();
    }

    private void OnFrame(MonitorFrame frame)
    {
        lock (_gate)
        {
            // Кадр мог начаться до закрытия: тормозить после него уже нельзя
            if (_isDisposed)
                return;

            Watch(frame);
            _hasSlowed = !_keeper.IsIdle;
        }
    }

    private void Watch(MonitorFrame frame)
    {
        var now = _time.GetTimestamp();
        var rules = _rules.Get();
        if (rules is { IsBackgroundOn: true, IsSlowingOn: true } != _isActing)
        {
            // Разрешение дали или забрали на ходу. Всё сначала: записанное пробой не должно само стать действием
            if (_isActing)
                EndAll(SlowEnd.SwitchedOff, frame.CapturedAtUtc, now);
            Reset();
            _isActing = !_isActing;
        }

        if (!rules.IsBackgroundOn)
        {
            Reset();
            _frameAt = null;
            Settle(frame, []);
            return;
        }

        // Ноутбук спал: что было всё это время, неизвестно
        if (_frameAt is { } before && _time.GetElapsedTime(before, now) > MemoryRuleEngine.MaxPause)
        {
            EndAll(SlowEnd.Slept, frame.CapturedAtUtc, before);
            Reset();
            _frameAt = null;
        }

        if (_frameAt is not { } last || frame.Tree.CpuPercent is not { } cpu)
        {
            StartStep(now);
            Settle(frame, []);
            return;
        }

        _load += cpu * _time.GetElapsedTime(last, now).TotalSeconds;
        _frameAt = now;
        var step = _time.GetElapsedTime(_stepAt, now);
        if (step < MinStep)
        {
            Follow(frame, now);
            return;
        }

        var (total, from) = (_load / step.TotalSeconds, _stepAt);
        StartStep(now);
        Check(frame, total, from, now);
    }

    private void StartStep(long now)
    {
        _frameAt = _stepAt = now;
        _load = 0;
    }

    /// <summary>
    /// Между шагами: человек открыл приторможенную программу, или она кого-то запустила. Ждать конца шага с этим незачем.
    /// </summary>
    private void Follow(MonitorFrame frame, long now)
    {
        if (_keeper.IsIdle)
            return;

        var (jobs, active, _) = Look(frame);
        foreach (var job in jobs)
        {
            if (active is not null && FindSlowed(job) is { } track && job.IsPartOf(active))
                End(track, SlowEnd.Opened, frame.CapturedAtUtc, now);
        }

        Settle(frame, jobs);
    }

    private (IReadOnlyList<BackgroundJob> Jobs, BackgroundJob? Active, FocusSample Focus) Look(MonitorFrame frame)
    {
        var focus = (FocusSample)_lastFocus;
        var jobs = BackgroundJob.From(frame, key => _describer.Describe(key).ImagePath);
        var active = focus.State == FocusState.Program
            ? jobs.FirstOrDefault(job => job.Members.Any(node => node.Key == focus.Key))
            : null;
        return (jobs, active, focus);
    }

    private Track? FindSlowed(BackgroundJob job) => _tracks.GetValueOrDefault(job.Key) is { Slowed: not null } track ? track : null;

    /// <summary>Возвращает приоритет всем, чья работа больше не приторможена.</summary>
    /// <param name="frame">Кто сейчас жив.</param>
    /// <param name="jobs">Все работы кадра. Пусто, если приторможенных среди них точно нет.</param>
    private void Settle(MonitorFrame frame, IReadOnlyList<BackgroundJob> jobs)
    {
        if (_keeper.IsIdle)
            return;

        // В пробе приторможенных нет. Если кто-то всё же остался, это следы прошлого запуска
        var wanted = _isActing ? jobs.Where(job => FindSlowed(job) is not null).SelectMany(job => job.Members) : [];
        _keeper.Settle([.. frame.Tree.All.Select(node => node.Sample)], wanted.Select(node => node.Key).ToHashSet());
    }

    /// <param name="frame">Последний кадр шага.</param>
    /// <param name="total">Средняя загрузка машины за шаг.</param>
    /// <param name="from">Когда шаг начался: загрузка измерена за всё время с этого места.</param>
    /// <param name="now">Когда кончился.</param>
    private void Check(MonitorFrame frame, double total, long from, long now)
    {
        var isLoaded = total >= BackgroundRule.BusyPercent;
        if (!_isBusy && !isLoaded)
        {
            Reset();
            Settle(frame, []);
            return;
        }

        if (_isBusy && HasHeld(ref _calmSince, total < BackgroundRule.CalmPercent, from, now, BackgroundRule.CalmFor))
        {
            EndAll(SlowEnd.CalmedDown, frame.CapturedAtUtc, now);
            Reset();
            Settle(frame, []);
            return;
        }

        _isBusy |= HasHeld(ref _busySince, isLoaded, from, now, BackgroundRule.BusyFor);

        var (jobs, active, focus) = Look(frame);
        ForgetGone(jobs, frame.CapturedAtUtc, now);
        var slowed = jobs.Where(job => FindSlowed(job) is not null).ToHashSet();
        foreach (var job in slowed)
        {
            if (FindEnd(_forecaster.Forecast(job, active, focus)) is { } end)
                End(_tracks[job.Key], end, frame.CapturedAtUtc, now);
        }

        // До новых решений: у того, кому пониженный приоритет только достался от другого, он кажется своим
        Settle(frame, jobs);
        foreach (var job in jobs)
        {
            if (slowed.Contains(job))
            {
                // В работе появились новые процессы
                if (_isActing && FindSlowed(job) is not null)
                    _keeper.Slow(job);
                continue;
            }

            var isHeavy = job.Total.CpuPercent >= BackgroundRule.HeavyPercent;
            if (!_tracks.TryGetValue(job.Key, out var track))
            {
                if (!isHeavy)
                    continue;
                _tracks.Add(job.Key, track = new Track());
            }

            track.Measure(job.Total.CpuPercent, isHeavy);
            if (HasHeld(ref track.HeavySince, isHeavy, from, now, BackgroundRule.BusyFor) && _isBusy && isLoaded)
                Judge(track, job, active, focus, total, frame.CapturedAtUtc, now);
        }
    }

    /// <summary>Работа тяжёлая, а процессор забит: притормозить её или записать, почему нельзя.</summary>
    private void Judge(Track track, BackgroundJob job, BackgroundJob? active, FocusSample focus, double total, DateTime atUtc, long now)
    {
        if (track.HasFailed)
            return;

        if (!track.IsAsked)
        {
            track.IsAsked = true;
            track.Lasting = _forecaster.FindLasting(job);
        }

        var forecast = track.Lasting ?? _forecaster.Forecast(job, active, focus);

        // Один и тот же отказ, пока процессор занят, повторять незачем
        if (forecast != SlowForecast.WouldSlow && !track.Told.Add(forecast))
            return;

        var result = forecast != SlowForecast.WouldSlow || !_isActing ? SlowResult.Recorded
            : _keeper.Slow(job) > 0 ? SlowResult.Slowed
            : SlowResult.Failed;
        var record = new RuleTrigger
        {
            AtUtc = atUtc,
            ProgramName = job.Name,
            ProgramPath = job.Path,
            HeldFor = BackgroundRule.BusyFor,
            PrivateBytes = job.Total.PrivateBytes,
            WorkingSetBytes = job.Total.WorkingSetBytes,
            Background = new BackgroundNote
            {
                CpuPercent = Math.Round(track.AverageCpu, 1),
                TotalCpuPercent = Math.Round(total, 1),
                StartedBy = job.Program.ImageName.Equals(job.Name, StringComparison.OrdinalIgnoreCase) ? null : job.Program.ImageName,
                Slow = forecast,
                Result = result,
            },
        };

        // Не вышло сейчас, не выйдет и через пять секунд: об этом хватит одной записи
        track.HasFailed = result == SlowResult.Failed;
        if (forecast == SlowForecast.WouldSlow && !track.HasFailed)
            track.Slowed = (record, now);
        Write(record);
    }

    /// <summary>Не узнали активное окно или звук: это ненадолго, и возвращать из-за этого незачем.</summary>
    private static SlowEnd? FindEnd(SlowForecast forecast) => forecast switch
    {
        SlowForecast.InUse => SlowEnd.Opened,
        SlowForecast.NobodyAtScreen => SlowEnd.NobodyAtScreen,
        SlowForecast.Sound => SlowEnd.Sound,
        _ => null,
    };

    private void ForgetGone(IReadOnlyList<BackgroundJob> jobs, DateTime atUtc, long now)
    {
        var alive = jobs.Select(job => job.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, track) in _tracks.Where(x => !alive.Contains(x.Key)).ToList())
        {
            End(track, SlowEnd.Exited, atUtc, now);
            _tracks.Remove(key);
        }
    }

    private void EndAll(SlowEnd end, DateTime atUtc, long now)
    {
        foreach (var track in _tracks.Values)
            End(track, end, atUtc, now);
    }

    private void End(Track track, SlowEnd end, DateTime atUtc, long now)
    {
        if (track.Slowed is not var (record, since))
            return;

        // Уйдёт человек из программы, и всё начнётся сначала: снова надо продержаться тяжёлой
        track.Slowed = null;
        track.HeavySince = null;
        track.Measure(0, isHeavy: false);
        Write(record with
        {
            AtUtc = atUtc,
            Background = record.Background! with { End = end, Lasted = TimeSpan.FromSeconds(Math.Round(_time.GetElapsedTime(since, now).TotalSeconds)) },
        });
    }

    private void Reset()
    {
        _tracks.Clear();
        _busySince = _calmSince = null;
        _isBusy = false;
    }

    private void Write(RuleTrigger record)
    {
        _log.Write(record);
        Recorded?.Invoke(record);
    }

    private bool HasHeld(ref long? since, bool isTrue, long from, long now, TimeSpan holdFor)
    {
        if (!isTrue)
        {
            since = null;
            return false;
        }

        since ??= from;
        return _time.GetElapsedTime(since.Value, now) >= holdFor;
    }

    /// <summary>Что известно об одной работе, пока процессор занят.</summary>
    private sealed class Track
    {
        public long? HeavySince;

        private double _sum;
        private int _count;

        public double AverageCpu => _count == 0 ? 0 : _sum / _count;

        /// <summary>Спрашивали ли уже, есть ли причина, которая сама не пройдёт.</summary>
        public bool IsAsked { get; set; }

        public SlowForecast? Lasting { get; set; }

        /// <summary>О каких отказах уже записано.</summary>
        public HashSet<SlowForecast> Told { get; } = [];

        public bool HasFailed { get; set; }

        /// <summary>Работа приторможена, а в пробе была бы: запись об этом и когда.</summary>
        public (RuleTrigger Record, long At)? Slowed { get; set; }

        public void Measure(double cpu, bool isHeavy) => (_sum, _count) = isHeavy ? (_sum + cpu, _count + 1) : (0, 0);
    }
}
