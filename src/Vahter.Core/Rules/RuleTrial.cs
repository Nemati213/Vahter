using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Пробный режим: смотрит на те же кадры, что и окно, и записывает, что сработало бы. Действий здесь нет намеренно,
/// и контроллер процессов сюда не передаётся.
/// </summary>
public sealed class RuleTrial : IDisposable
{
    // Окно на экране: кадр раз в секунду, у часов: раз в пять. Правилам хватает второго, но таймер бывает чуть раньше срока
    private static readonly TimeSpan MinStep = TimeSpan.FromSeconds(4.5);

    private readonly IProcessMonitor _monitor;
    private readonly IFocusSource _focus;
    private readonly IProcessDescriber _describer;
    private readonly IRuleStore _rules;
    private readonly IRuleLog _log;
    private readonly CloseForecaster _forecaster;
    private readonly TimeProvider _time;
    private readonly MemoryRuleEngine _engine;

    // Пишет поток, который следит за окнами. Обёртка в object, чтобы подменять целиком
    private volatile object _lastFocus = FocusSample.Unknown;
    private volatile IReadOnlyList<WatchedProgram> _programs = [];

    // Только для потока, который приносит кадры
    private long? _checkedAt;

    /// <remarks>За активным окном начинает следить приложение. Пока не начало, оно неизвестно.</remarks>
    public RuleTrial(
        IProcessMonitor monitor,
        IFocusSource focus,
        IProcessDescriber describer,
        IRuleStore rules,
        IRuleLog log,
        CloseForecaster forecaster,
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
        _engine = new MemoryRuleEngine(time);
        _focus.Observed += OnFocus;
        _monitor.FrameReady += OnFrame;
    }

    /// <summary>В записях появилось новое. Приходит из фонового потока.</summary>
    public event Action? Triggered;

    /// <summary>Программы из последнего кадра: из них выбирают, для кого правило.</summary>
    public IReadOnlyList<WatchedProgram> Programs => _programs;

    public void Dispose()
    {
        _monitor.FrameReady -= OnFrame;
        _focus.Observed -= OnFocus;
    }

    private void OnFocus(FocusSample sample) => _lastFocus = sample;

    private void OnFrame(MonitorFrame frame)
    {
        if (_checkedAt is { } last && _time.GetElapsedTime(last) < MinStep)
            return;

        _checkedAt = _time.GetTimestamp();
        var programs = WatchedProgram.From(frame.Programs, key => _describer.Describe(key).ImagePath);
        _programs = programs;

        var matches = _engine.Evaluate(programs, _rules.Get(), frame.CapturedAtUtc);
        foreach (var match in matches)
            _log.Write(Describe(match, frame));
        if (matches.Count > 0)
            Triggered?.Invoke();
    }

    private RuleTrigger Describe(RuleMatch match, MonitorFrame frame) => new()
    {
        AtUtc = frame.CapturedAtUtc,
        ProgramName = match.Program.Name,
        ProgramPath = match.Program.Path,
        LimitBytes = match.Limit?.Bytes,
        HeldFor = match.Limit?.HoldFor ?? GrowthRule.HoldFor,
        GrowthBytes = match.GrowthBytes,
        PrivateBytes = match.Program.PrivateBytes,
        WorkingSetBytes = match.Program.WorkingSetBytes,
        Close = _forecaster.Forecast(match.Program, frame, (FocusSample)_lastFocus),
    };
}
