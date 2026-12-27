namespace Vahter.Core.Rules;

/// <param name="Program">На ком сработало.</param>
/// <param name="Rule">Какое правило.</param>
/// <param name="AveragePercent">Сколько процессора программа занимала в среднем, пока была выше предела.</param>
public sealed record CpuMatch(WatchedProgram Program, CpuRule Rule, double AveragePercent);

/// <summary>
/// Решает, какие правила про процессор сработали. Загрузка прыгает каждую секунду, поэтому с пределом сравнивается средняя
/// за <see cref="Step"/>: короткая передышка отсчёт не сбрасывает. Не потокобезопасен.
/// </summary>
/// <param name="time">Монотонные часы: перевод стенных на счёт не влияет.</param>
public sealed class CpuRuleEngine(TimeProvider time)
{
    internal static readonly TimeSpan Step = TimeSpan.FromSeconds(30);

    /// <summary>Столько программа должна пробыть ниже предела, чтобы правило могло сработать снова.</summary>
    internal static readonly TimeSpan CalmFor = TimeSpan.FromMinutes(5);

    private Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private long? _lastAt;

    /// <summary>Вызывать на каждом кадре: загрузка в нём измерена только с прошлого кадра.</summary>
    /// <param name="programs">Все живые программы. Кого здесь нет, тот закрылся и забыт.</param>
    /// <param name="rules">Правила на этот момент.</param>
    /// <returns>Только то, что сработало сейчас.</returns>
    public IReadOnlyList<CpuMatch> Evaluate(IReadOnlyList<WatchedProgram> programs, IReadOnlyList<CpuRule> rules)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(rules);

        var now = time.GetTimestamp();
        var passed = _lastAt is { } last ? time.GetElapsedTime(last, now) : TimeSpan.Zero;
        _lastAt = now;

        var tracks = new Dictionary<string, Track>(StringComparer.Ordinal);
        var matches = new List<CpuMatch>();
        foreach (var rule in rules)
        {
            // Загрузка неизвестна, только пока программа запускается
            if (!rule.IsOn || programs.FirstOrDefault(x => x.Key == rule.Program.Key) is not { CpuPercent: { } cpu } program)
                continue;

            if (!_tracks.TryGetValue(program.Key, out var track) || track.Rule != rule)
            {
                tracks[program.Key] = new Track(time, rule, now);
                continue;
            }

            tracks[program.Key] = track;

            // Замеров не было: ноутбук спал, и чем программа была занята, неизвестно
            if (passed > MemoryRuleEngine.MaxPause)
                track.StartAgain(now);
            else if (track.Add(cpu, passed, now) is { } average)
                matches.Add(new CpuMatch(program, rule, average));
        }

        _tracks = tracks;
        return matches;
    }

    /// <summary>Что известно об одной программе. Загрузка копится как проценты, умноженные на секунды.</summary>
    private sealed class Track(TimeProvider time, CpuRule rule, long now)
    {
        private long _stepAt = now;
        private double _stepLoad;
        private long? _aboveSince;
        private double _aboveLoad;
        private long? _calmSince;
        private bool _hasFired;

        public CpuRule Rule => rule;

        public void StartAgain(long now)
        {
            (_stepAt, _stepLoad) = (now, 0);
            _aboveSince = _calmSince = null;
        }

        /// <returns>Средняя загрузка за всё время выше предела, если правило сработало.</returns>
        public double? Add(double cpu, TimeSpan passed, long now)
        {
            _stepLoad += cpu * passed.TotalSeconds;
            var step = time.GetElapsedTime(_stepAt, now);
            if (step < Step)
                return null;

            var (from, load) = (_stepAt, _stepLoad);
            (_stepAt, _stepLoad) = (now, 0);
            if (load / step.TotalSeconds < rule.Percent)
            {
                _aboveSince = null;
                _calmSince ??= from;
                if (time.GetElapsedTime(_calmSince.Value, now) >= CalmFor)
                    _hasFired = false;
                return null;
            }

            _calmSince = null;
            if (_aboveSince is null)
                (_aboveSince, _aboveLoad) = (from, 0);
            _aboveLoad += load;

            var held = time.GetElapsedTime(_aboveSince.Value, now);
            if (_hasFired || held < rule.HoldFor)
                return null;

            _hasFired = true;
            return _aboveLoad / held.TotalSeconds;
        }
    }
}
