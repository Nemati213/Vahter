namespace Vahter.Core.Rules;

/// <param name="Program">На ком сработало.</param>
/// <param name="Limit">Своё правило, null: это готовое <see cref="GrowthRule"/>.</param>
/// <param name="GrowthBytes">На сколько выросла. Ноль у своего правила: оно смотрит на размер.</param>
public sealed record RuleMatch(WatchedProgram Program, LimitRule? Limit, long GrowthBytes);

/// <summary>
/// Решает, какие правила сработали. Помнит прошлые замеры, но сам ничего не измеряет и никого не трогает.
/// Не потокобезопасен.
/// </summary>
/// <param name="time">Монотонные часы: перевод стенных на счёт не влияет.</param>
public sealed class MemoryRuleEngine(TimeProvider time)
{
    /// <summary>Замеров не было дольше: ноутбук спал. Держалась ли программа всё это время, неизвестно.</summary>
    internal static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(30);

    /// <summary>До какой доли предела надо опуститься, чтобы правило могло сработать снова. Иначе оно мигало бы на границе.</summary>
    internal const double Rearm = 0.9;

    private Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private long? _lastAt;

    /// <param name="programs">Все живые программы. Кого здесь нет, тот закрылся и забыт.</param>
    /// <param name="rules">Правила на этот момент.</param>
    /// <param name="nowUtc">Время замера: по нему узнаётся возраст программы.</param>
    /// <returns>Только то, что сработало сейчас. Пока ничего не изменилось, второй раз то же самое не приходит.</returns>
    public IReadOnlyList<RuleMatch> Evaluate(IReadOnlyList<WatchedProgram> programs, RuleSet rules, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(rules);

        var now = time.GetTimestamp();
        var isAfterPause = _lastAt is { } last && time.GetElapsedTime(last, now) > MaxPause;
        _lastAt = now;

        var limits = rules.Limits.Where(rule => rule.IsOn).ToDictionary(rule => rule.Program.Key, StringComparer.Ordinal);
        var tracks = new Dictionary<string, Track>(programs.Count, StringComparer.Ordinal);
        var matches = new List<RuleMatch>();
        foreach (var program in programs)
        {
            var track = _tracks.GetValueOrDefault(program.Key) ?? new Track(time);
            tracks[program.Key] = track;
            if (isAfterPause)
                track.StartHoldingAgain();

            var isSettled = rules.IsGrowthOn && nowUtc - program.Roots[0].StartedAtUtc >= GrowthRule.SettleTime;
            if (track.CheckGrowth(program.PrivateBytes, now, isSettled) is { } growth)
                matches.Add(new RuleMatch(program, null, growth));
            if (track.CheckLimit(program.PrivateBytes, now, limits.GetValueOrDefault(program.Key)))
                matches.Add(new RuleMatch(program, limits[program.Key], 0));
        }

        _tracks = tracks;
        return matches;
    }

    /// <summary>Что известно об одной программе.</summary>
    private sealed class Track(TimeProvider time)
    {
        // Самое низкое место за окно стоит первым, дальше только те, что станут самыми низкими после него
        private readonly List<(long At, long Bytes)> _lows = [];
        private long? _grownSince;

        private LimitRule? _limit;
        private long? _aboveSince;
        private bool _hasFired;

        public void StartHoldingAgain() => _grownSince = _aboveSince = null;

        /// <returns>На сколько выросла, если правило сработало.</returns>
        public long? CheckGrowth(long bytes, long now, bool isWatched)
        {
            if (!isWatched)
            {
                _lows.Clear();
                _grownSince = null;
                return null;
            }

            _lows.RemoveAll(low => low.Bytes >= bytes || time.GetElapsedTime(low.At, now) > GrowthRule.Window);
            _lows.Add((now, bytes));

            var growth = bytes - _lows[0].Bytes;
            if (!HasHeld(ref _grownSince, growth >= GrowthRule.Bytes, now, GrowthRule.HoldFor))
                return null;

            // Дальше рост считается отсюда: скажем снова, только если она вырастет ещё на столько же
            _lows.Clear();
            _lows.Add((now, bytes));
            _grownSince = null;
            return growth;
        }

        public bool CheckLimit(long bytes, long now, LimitRule? limit)
        {
            if (_limit != limit)
            {
                _limit = limit;
                _aboveSince = null;
                _hasFired = false;
            }

            if (limit is null)
                return false;

            if (bytes < limit.Bytes * Rearm)
                _hasFired = false;
            if (!HasHeld(ref _aboveSince, bytes >= limit.Bytes, now, limit.HoldFor) || _hasFired)
                return false;

            return _hasFired = true;
        }

        private bool HasHeld(ref long? since, bool isTrue, long now, TimeSpan holdFor)
        {
            if (!isTrue)
            {
                since = null;
                return false;
            }

            since ??= now;
            return time.GetElapsedTime(since.Value, now) >= holdFor;
        }
    }
}
