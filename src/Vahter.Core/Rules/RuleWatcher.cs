using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Проверяет правила на тех же кадрах, что и окно, и записывает, что сработало. Сам никого не трогает: о предупреждении
/// сообщает событием, а о закрытии просит <see cref="RuleCloser"/>.
/// </summary>
public sealed class RuleWatcher : IDisposable
{
    // Окно на экране: кадр раз в секунду, у часов: раз в пять. Правилам хватает второго, но таймер бывает чуть раньше срока
    private static readonly TimeSpan MinStep = TimeSpan.FromSeconds(4.5);

    private readonly IProcessMonitor _monitor;
    private readonly IFocusSource _focus;
    private readonly IProcessDescriber _describer;
    private readonly IRuleStore _rules;
    private readonly IRuleLog _log;
    private readonly CloseForecaster _forecaster;
    private readonly RuleCloser _closer;
    private readonly TimeProvider _time;
    private readonly MemoryRuleEngine _engine;
    private readonly CpuRuleEngine _cpu;

    // Пишет поток, который следит за окнами. Обёртка в object, чтобы подменять целиком
    private volatile object _lastFocus = FocusSample.Unknown;
    private volatile IReadOnlyList<WatchedProgram> _programs = [];

    // Только для потока, который приносит кадры
    private long? _checkedAt;

    /// <remarks>За активным окном начинает следить приложение. Пока не начало, оно неизвестно.</remarks>
    public RuleWatcher(
        IProcessMonitor monitor,
        IFocusSource focus,
        IProcessDescriber describer,
        IRuleStore rules,
        IRuleLog log,
        CloseForecaster forecaster,
        RuleCloser closer,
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
        _closer = closer;
        _time = time;
        _engine = new MemoryRuleEngine(time);
        _cpu = new CpuRuleEngine(time);
        _focus.Observed += OnFocus;
        _monitor.FrameReady += OnFrame;
    }

    /// <summary>Правило сработало, запись об этом уже сделана. Приходит из фонового потока.</summary>
    public event Action<RuleTrigger>? Triggered;

    /// <summary>Программы из последнего кадра: из них выбирают, для кого правило.</summary>
    public IReadOnlyList<WatchedProgram> Programs => _programs;

    public void Dispose()
    {
        _monitor.FrameReady -= OnFrame;
        _focus.Observed -= OnFocus;
    }

    internal static RuleTrigger Describe(RuleMatch match, DateTime atUtc, CloseForecast close) => new()
    {
        AtUtc = atUtc,
        ProgramName = match.Program.Name,
        ProgramPath = match.Program.Path,
        LimitBytes = match.Limit?.Bytes,
        HeldFor = match.Limit?.HoldFor ?? GrowthRule.HoldFor,
        GrowthBytes = match.GrowthBytes,
        PrivateBytes = match.Program.PrivateBytes,
        WorkingSetBytes = match.Program.WorkingSetBytes,
        Close = close,
    };

    private void OnFocus(FocusSample sample) => _lastFocus = sample;

    private void OnFrame(MonitorFrame frame)
    {
        // Память меняется медленно, а загрузка измерена только с прошлого кадра: правилам про процессор нужны все кадры
        var rules = _rules.Get();
        var isEarly = _checkedAt is { } last && _time.GetElapsedTime(last) < MinStep;
        if (isEarly && !rules.CpuLimits.Any(rule => rule.IsOn))
            return;

        var programs = WatchedProgram.From(frame.Programs, key => _describer.Describe(key).ImagePath);
        _programs = programs;
        CheckCpu(programs, rules, frame.CapturedAtUtc);
        if (isEarly)
            return;

        _checkedAt = _time.GetTimestamp();
        var focus = (FocusSample)_lastFocus;
        foreach (var match in _engine.Evaluate(programs, rules, frame.CapturedAtUtc))
        {
            var reaction = match.Limit?.Reaction ?? rules.OnGrowth;
            var trigger = Describe(match, frame.CapturedAtUtc, _forecaster.Forecast(match.Program, frame, focus)) with { Reaction = reaction };
            _log.Write(trigger);
            if (reaction == RuleReaction.Close)
                _closer.Ask(match);
            Triggered?.Invoke(trigger);
        }

        _closer.Check(programs, rules, frame, focus);
    }

    private void CheckCpu(IReadOnlyList<WatchedProgram> programs, RuleSet rules, DateTime atUtc)
    {
        foreach (var (program, rule, average) in _cpu.Evaluate(programs, rules.CpuLimits))
        {
            var trigger = new RuleTrigger
            {
                AtUtc = atUtc,
                ProgramName = program.Name,
                ProgramPath = program.Path,
                HeldFor = rule.HoldFor,
                PrivateBytes = program.PrivateBytes,
                WorkingSetBytes = program.WorkingSetBytes,
                Reaction = rule.Reaction,
                Cpu = new CpuNote { LimitPercent = rule.Percent, AveragePercent = Math.Round(average, 1) },
            };
            _log.Write(trigger);
            Triggered?.Invoke(trigger);
        }
    }
}
