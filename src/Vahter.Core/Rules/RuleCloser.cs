using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>Предупреждение, которое пора показать: через <see cref="RuleCloser.Notice"/> программа закроется.</summary>
/// <param name="Key">Ключ программы: по нему отменяют.</param>
/// <param name="ProgramName">Кого закроет.</param>
/// <param name="ProgramPath">Где она лежит: по одному имени разные программы не отличить.</param>
/// <param name="PrivateBytes">Сколько у неё выделено.</param>
/// <param name="WorkingSetBytes">Сколько в оперативке: больше этого не освободится.</param>
/// <param name="Others">Что ещё закроется вместе с ней, имена файлов. Браузер, открытый из мессенджера, входит в мессенджер.</param>
public sealed record CloseWarning(
    string Key, string ProgramName, string? ProgramPath, long PrivateBytes, long WorkingSetBytes, IReadOnlyList<string> Others);

/// <summary>
/// Закрывает программы по правилам. Правило только просит, а закрытие ждёт, пока станет можно, предупреждает за минуту и всю
/// эту минуту перепроверяет, что можно до сих пор. За раз закрывается одна программа: после неё памяти может уже хватить.
/// </summary>
/// <param name="controller">
/// Действия с правами приложения и с той же строгой политикой, что у <paramref name="forecaster"/>. Без службы: ей не передать,
/// что приказало правило, а не человек.
/// </param>
/// <param name="forecaster">Можно ли закрывать прямо сейчас.</param>
/// <param name="log">Записи правил.</param>
/// <param name="nameOf">Как назвать правило в журнале действий. null: готовое <see cref="GrowthRule"/>.</param>
/// <param name="time">Часы.</param>
public sealed class RuleCloser(
    IProcessController controller,
    CloseForecaster forecaster,
    IRuleLog log,
    Func<LimitRule?, string> nameOf,
    TimeProvider time) : IAsyncDisposable
{
    /// <summary>Столько у человека есть, чтобы отменить.</summary>
    public static readonly TimeSpan Notice = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();

    // Просьбы правил, которые пока нельзя или рано выполнить
    private readonly List<Wish> _wishes = [];
    private Countdown? _countdown;
    private Task _closing = Task.CompletedTask;
    private string? _closingKey;
    private long? _checkedAt;
    private bool _disposed;

    /// <summary>
    /// Предупреждение надо показать, а null значит убрать. Как и остальные события, приходит из фонового потока:
    /// в обработчике работу только ставить в очередь.
    /// </summary>
    public event Action<CloseWarning?>? WarningChanged;

    /// <summary>Дело кончилось: закрыта, не закрыта или отменена. Запись об этом уже сделана.</summary>
    public event Action<RuleTrigger>? Finished;

    /// <summary>Правило сработало и просит закрыть. Закроется ли, решат следующие проверки.</summary>
    public void Ask(RuleMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);

        lock (_gate)
        {
            // Сработало и второе правило, а отсчёт для этой программы уже идёт: начинать его заново незачем
            if (_countdown?.Wish.Key == match.Program.Key)
                return;

            _wishes.RemoveAll(wish => wish.Key == match.Program.Key);
            _wishes.Add(new Wish(match, time.GetTimestamp()));
        }
    }

    /// <summary>Каждый проверенный кадр. Здесь начинается и обрывается отсчёт, и здесь же программа закрывается.</summary>
    public void Check(IReadOnlyList<WatchedProgram> programs, RuleSet rules, MonitorFrame frame, FocusSample focus)
    {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            var now = time.GetTimestamp();
            var isAfterPause = _checkedAt is { } last && time.GetElapsedTime(last, now) > MemoryRuleEngine.MaxPause;
            _checkedAt = now;
            if (_disposed || !_closing.IsCompleted)
                return;

            _wishes.RemoveAll(wish => Find(wish, programs) is not { } program || !IsStillTrue(wish, program, rules, now));

            // После сна отсчёт начинается заново: пока ноутбук спал, предупреждения никто не видел
            if (_countdown is { } countdown
                && (isAfterPause || !_wishes.Contains(countdown.Wish) || !CanClose(Find(countdown.Wish, programs)!)))
            {
                StopCountdown();
            }

            if (_countdown is { } running)
            {
                if (time.GetElapsedTime(running.StartedAt, now) >= Notice)
                    Close(running.Wish, Find(running.Wish, programs)!);
                return;
            }

            // Первой та, что занимает больше всех оперативки: после неё остальных можно и не трогать
            var next = _wishes
                .Select(wish => (Wish: wish, Program: Find(wish, programs)!))
                .OrderByDescending(x => x.Program.WorkingSetBytes)
                .FirstOrDefault(x => CanClose(x.Program));
            if (next.Wish is null)
                return;

            _countdown = new Countdown(next.Wish, now);
            WarningChanged?.Invoke(Describe(next.Program, frame));
        }

        bool CanClose(WatchedProgram program) => forecaster.Forecast(program, frame, focus) == CloseForecast.WouldClose;
    }

    /// <summary>Человек нажал «Не закрывать». До следующего срабатывания правило эту программу не тронет.</summary>
    /// <returns>false, если поздно: программа уже закрывается.</returns>
    public bool TryCancel(string key)
    {
        Wish? wish;
        lock (_gate)
        {
            if (_closingKey == key && !_closing.IsCompleted)
                return false;

            // Отсчёт мог оборваться сам за миг до щелчка. Человек всё равно сказал «нет», и просьбу надо забыть
            wish = _wishes.Find(x => x.Key == key);
            if (wish is null)
                return true;

            _wishes.Remove(wish);
            if (_countdown?.Wish == wish)
                StopCountdown();
        }

        Finished?.Invoke(Record(wish.Match, wish.Match.Program, RuleStep.Cancelled));
        return true;
    }

    /// <summary>Больше никого не закроет. Начатое закрытие доводится до конца: половина программы хуже, чем вся или никакая.</summary>
    public async ValueTask DisposeAsync()
    {
        Task closing;
        lock (_gate)
        {
            _disposed = true;
            _wishes.Clear();
            StopCountdown();
            closing = _closing;
        }

        await closing.ConfigureAwait(false);
    }

    private static WatchedProgram? Find(Wish wish, IReadOnlyList<WatchedProgram> programs) =>
        programs.FirstOrDefault(program => program.Key == wish.Key);

    /// <summary>Правило всё ещё включено и всё ещё просит закрыть, а программа всё ещё большая.</summary>
    private bool IsStillTrue(Wish wish, WatchedProgram program, RuleSet rules, long now)
    {
        if (wish.Match.Limit is { } limit)
            return limit.Reaction == RuleReaction.Close && rules.Limits.Contains(limit) && program.PrivateBytes >= limit.Bytes;

        // «Выросла за час» через час уже неправда, даже если она такой и осталась
        var before = wish.Match.Program.PrivateBytes - wish.Match.GrowthBytes;
        return rules is { IsGrowthOn: true, OnGrowth: RuleReaction.Close }
            && program.PrivateBytes - before >= GrowthRule.Bytes
            && time.GetElapsedTime(wish.AskedAt, now) <= GrowthRule.Window;
    }

    private static CloseWarning Describe(WatchedProgram program, MonitorFrame frame) => new(
        program.Key,
        program.Name,
        program.Path,
        program.PrivateBytes,
        program.WorkingSetBytes,
        [.. CloseForecaster.Members(program, frame)
            .Select(node => node.Sample.ImageName)
            .Where(name => !name.Equals(program.Name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)]);

    private void StopCountdown()
    {
        if (_countdown is null)
            return;

        _countdown = null;
        WarningChanged?.Invoke(null);
    }

    private void Close(Wish wish, WatchedProgram program)
    {
        _wishes.Remove(wish);
        _countdown = null;
        _closingKey = program.Key;

        // Не здесь: закрытие ждёт Windows, а этот поток приносит кадры всему окну
        _closing = Task.Run(() =>
        {
            try
            {
                var by = ActionInitiator.Rule(nameOf(wish.Match.Limit));
                var results = program.Roots.Select(root => controller.KillTree(root, by)).ToList();
                Finished?.Invoke(Record(wish.Match, program, Sum(results)));
            }
            finally
            {
                WarningChanged?.Invoke(null);
            }
        });
    }

    internal static RuleStep Sum(List<TreeResult> trees)
    {
        if (trees.TrueForAll(tree => !IsGone(tree.Root)))
            return RuleStep.NotClosed;

        return trees.TrueForAll(tree => IsGone(tree.Root) && tree.Items.All(item => IsGone(item.Result)))
            ? RuleStep.Closed
            : RuleStep.PartlyClosed;
    }

    private static bool IsGone(ActionResult result) => result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited;

    private RuleTrigger Record(RuleMatch match, WatchedProgram program, RuleStep step)
    {
        var record = RuleWatcher.Describe(match with { Program = program }, time.GetUtcNow().UtcDateTime, CloseForecast.WouldClose) with
        {
            Reaction = RuleReaction.Close,
            Step = step,
        };
        log.Write(record);
        return record;
    }

    /// <param name="Match">Что сработало.</param>
    /// <param name="AskedAt">Когда.</param>
    private sealed record Wish(RuleMatch Match, long AskedAt)
    {
        public string Key => Match.Program.Key;
    }

    private sealed record Countdown(Wish Wish, long StartedAt);
}
