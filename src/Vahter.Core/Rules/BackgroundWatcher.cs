using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Проба <see cref="BackgroundRule"/>: следит за загрузкой и записывает, какую работу притормозил бы и когда вернул бы как было.
/// Приоритетов не меняет и никого не трогает.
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
    private readonly TimeProvider _time;

    // Пишет поток, который следит за окнами. Обёртка в object, чтобы подменять целиком
    private volatile object _lastFocus = FocusSample.Unknown;

    // Дальше только для потока, который приносит кадры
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
        _time = time;
        _focus.Observed += OnFocus;
        _monitor.FrameReady += OnFrame;
    }

    /// <summary>Появилась запись. Приходит из фонового потока.</summary>
    public event Action<RuleTrigger>? Recorded;

    public void Dispose()
    {
        _monitor.FrameReady -= OnFrame;
        _focus.Observed -= OnFocus;
    }

    private void OnFocus(FocusSample sample) => _lastFocus = sample;

    private void OnFrame(MonitorFrame frame)
    {
        var now = _time.GetTimestamp();
        if (!_rules.Get().IsBackgroundOn)
        {
            Reset();
            _frameAt = null;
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
            return;
        }

        _load += cpu * _time.GetElapsedTime(last, now).TotalSeconds;
        _frameAt = now;
        var step = _time.GetElapsedTime(_stepAt, now);
        if (step < MinStep)
            return;

        var (total, from) = (_load / step.TotalSeconds, _stepAt);
        StartStep(now);
        Check(frame, total, from, now);
    }

    private void StartStep(long now)
    {
        _frameAt = _stepAt = now;
        _load = 0;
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
            return;
        }

        if (_isBusy && HasHeld(ref _calmSince, total < BackgroundRule.CalmPercent, from, now, BackgroundRule.CalmFor))
        {
            EndAll(SlowEnd.CalmedDown, frame.CapturedAtUtc, now);
            Reset();
            return;
        }

        _isBusy |= HasHeld(ref _busySince, isLoaded, from, now, BackgroundRule.BusyFor);

        var focus = (FocusSample)_lastFocus;
        var jobs = BackgroundJob.From(frame, key => _describer.Describe(key).ImagePath);
        var active = focus.State == FocusState.Program
            ? jobs.FirstOrDefault(job => job.Members.Any(node => node.Key == focus.Key))
            : null;

        ForgetGone(jobs, frame.CapturedAtUtc, now);
        foreach (var job in jobs)
        {
            var isHeavy = job.Total.CpuPercent >= BackgroundRule.HeavyPercent;
            if (!_tracks.TryGetValue(job.Key, out var track))
            {
                if (!isHeavy)
                    continue;
                _tracks.Add(job.Key, track = new Track());
            }

            if (track.Slowed is not null)
            {
                if (FindEnd(_forecaster.Forecast(job, active, focus)) is { } end)
                    End(track, end, frame.CapturedAtUtc, now);
                continue;
            }

            track.Measure(job.Total.CpuPercent, isHeavy);
            if (HasHeld(ref track.HeavySince, isHeavy, from, now, BackgroundRule.BusyFor) && _isBusy && isLoaded)
                Judge(track, job, active, focus, total, frame.CapturedAtUtc, now);
        }
    }

    /// <summary>Работа тяжёлая, а процессор забит: притормозить её или записать, почему нельзя.</summary>
    private void Judge(Track track, BackgroundJob job, BackgroundJob? active, FocusSample focus, double total, DateTime atUtc, long now)
    {
        if (!track.IsAsked)
        {
            track.IsAsked = true;
            track.Lasting = _forecaster.FindLasting(job);
        }

        var forecast = track.Lasting ?? _forecaster.Forecast(job, active, focus);

        // Один и тот же отказ, пока процессор занят, повторять незачем
        if (forecast != SlowForecast.WouldSlow && !track.Told.Add(forecast))
            return;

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
            },
        };
        if (forecast == SlowForecast.WouldSlow)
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

        /// <summary>Работу притормозили бы: запись об этом и когда.</summary>
        public (RuleTrigger Record, long At)? Slowed { get; set; }

        public void Measure(double cpu, bool isHeavy) => (_sum, _count) = isHeavy ? (_sum + cpu, _count + 1) : (0, 0);
    }
}
