using Vahter.Core.Actions;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;

namespace Vahter.Core.Rules;

/// <param name="Program">Чья это была просьба. null: программа уже закрылась.</param>
/// <param name="Root">Чем кончилось для самой программы, а не для того, что она запустила.</param>
/// <param name="Left">Сколько процессов переключить не вышло.</param>
public sealed record EcoChange(EcoProgram? Program, ActionResult Root, int Left);

/// <summary>
/// Держит в экономичном режиме программы, которым его включил человек: саму программу и всё, что она запустила.
/// Режим от родителя к детям не переходит, поэтому новых надо искать в каждом кадре.
/// </summary>
/// <remarks>
/// Каждый процесс переключается один раз. Браузеры меняют себе режим сами, и спорить с ними незачем: вкладку, которую
/// человек открыл, браузер ускорит, а остальные так и останутся медленными.
/// </remarks>
public sealed class EcoKeeper : IDisposable
{
    private readonly IProcessMonitor _monitor;
    private readonly IProcessDescriber _describer;
    private readonly IRuleStore _rules;
    private readonly IProcessController _controller;
    private readonly Func<ProcessKey, SpeedMode?> _modeOf;
    private readonly Func<EcoProgram, string> _nameOf;

    // Просьба человека и очередной кадр приходят из разных потоков
    private readonly Lock _gate = new();
    private readonly Dictionary<ProcessKey, Track> _tracks = [];
    private bool _hasLooked;

    /// <param name="monitor">Откуда кадры.</param>
    /// <param name="describer">Пути к файлам.</param>
    /// <param name="rules">Здесь помнится, кому режим включён.</param>
    /// <param name="controller">Действия со строгой политикой правил и без службы: её канал такой команды не знает.</param>
    /// <param name="modeOf">Какой режим у процесса сейчас, null, если узнать нельзя.</param>
    /// <param name="nameOf">Как назвать в журнале то, что сделано без человека.</param>
    public EcoKeeper(
        IProcessMonitor monitor,
        IProcessDescriber describer,
        IRuleStore rules,
        IProcessController controller,
        Func<ProcessKey, SpeedMode?> modeOf,
        Func<EcoProgram, string> nameOf)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        _monitor = monitor;
        _describer = describer;
        _rules = rules;
        _controller = controller;
        _modeOf = modeOf;
        _nameOf = nameOf;
        _monitor.FrameReady += OnFrame;
    }

    public void Dispose() => _monitor.FrameReady -= OnFrame;

    /// <summary>Можно звать из любого потока.</summary>
    public bool IsOn(ProgramSummary program, string? path)
    {
        ArgumentNullException.ThrowIfNull(program);

        var programs = _rules.Get().EcoPrograms;
        return programs.Count > 0 && Find(programs, Identify(program, path).Key) is not null;
    }

    /// <summary>Открывает процессы, поэтому не из потока интерфейса.</summary>
    /// <param name="programId"><see cref="ProgramSummary.Id"/> из последнего кадра.</param>
    /// <param name="isOn">Включить или снять.</param>
    /// <returns>null, если выбор не записался на диск. Тогда ничего не изменилось.</returns>
    public EcoChange? Turn(string programId, bool isOn)
    {
        lock (_gate)
        {
            if (_monitor.LastFrame is not { } frame || frame.Programs.FirstOrDefault(x => x.Id == programId) is not { } summary)
                return new EcoChange(null, ActionResult.AlreadyExited, 0);

            var program = Identify(summary, PathOf(summary));
            if (!TrySave(program, isOn))
                return null;

            var results = Sync(frame, ActionInitiator.User);
            var root = Sum(summary, results);
            if (isOn && !root.Succeeded)
            {
                // Самой программе режим не достался: флажок обещал бы то, чего нет
                TrySave(program, isOn: false);
                Sync(frame, ActionInitiator.User);
            }

            return new EcoChange(program, root, results.Values.Count(result => !IsFine(result)));
        }
    }

    private static EcoProgram? Find(IReadOnlyList<EcoProgram> programs, string key) => programs.FirstOrDefault(x => x.Key == key);

    private static bool IsFine(ActionResult result) => result.Outcome is ActionOutcome.Done or ActionOutcome.AlreadyExited;

    private static EcoProgram Identify(ProgramSummary program, string? path)
    {
        var identity = WatchedProgram.IdentityOf(program, path);
        return new EcoProgram(identity?.Key ?? program.Id, program.ImageName, IsOneRun: identity is null, path);
    }

    /// <summary>Успех, если вышло хоть с одним корнем. У остальных причина обычно та же, и хватает первой.</summary>
    private static ActionResult Sum(ProgramSummary program, Dictionary<ProcessKey, ActionResult> results)
    {
        var roots = program.Roots.Select(key => results.GetValueOrDefault(key, ActionResult.Done)).ToList();
        return roots.Exists(result => result.Succeeded) ? ActionResult.Done : roots[0];
    }

    private string? PathOf(ProgramSummary program) => _describer.Describe(program.Roots[0]).ImagePath;

    private bool TrySave(EcoProgram program, bool isOn) => _rules.TryUpdate(rules => rules with
    {
        EcoPrograms = [.. rules.EcoPrograms.Where(x => x.Key != program.Key), .. isOn ? [program] : Array.Empty<EcoProgram>()],
    });

    private void OnFrame(MonitorFrame frame)
    {
        lock (_gate)
        {
            if (_tracks.Count > 0 || _rules.Get().EcoPrograms.Count > 0)
                Sync(frame, by: null);
            _hasLooked = true;
        }
    }

    /// <summary>Приводит процессы к тому, что выбрал человек: новых переключает, лишних возвращает.</summary>
    /// <param name="frame">Кто сейчас жив.</param>
    /// <param name="by">null: это не просьба человека, а сам Vahter.</param>
    /// <returns>Чем кончилось для тех, кого трогали сейчас.</returns>
    private Dictionary<ProcessKey, ActionResult> Sync(MonitorFrame frame, ActionInitiator? by)
    {
        var chosen = _rules.Get().EcoPrograms;
        var results = new Dictionary<ProcessKey, ActionResult>();
        foreach (var gone in _tracks.Keys.Where(key => !frame.Tree.Contains(key)).ToList())
            _tracks.Remove(gone);

        // Родитель мог закрыться, и тогда его дети в кадре уже отдельная программа. Но запустила их всё равно эта
        var wanted = new Dictionary<ProcessKey, EcoProgram>();
        var allRoots = CloseForecaster.AllRoots(frame);
        foreach (var (key, track) in _tracks)
        {
            if (Find(chosen, track.Program.Key) is { } program)
                Want([key], program);
        }

        var ended = chosen.Where(program => program.IsOneRun).ToDictionary(program => program.Key, StringComparer.Ordinal);
        foreach (var summary in frame.Programs)
        {
            if (Find(chosen, Identify(summary, PathOf(summary)).Key) is not { } program)
                continue;

            ended.Remove(program.Key);
            Want(summary.Roots, program);
        }

        // Запуск кончился, а с ним и режим
        if (ended.Count > 0)
        {
            _rules.TryUpdate(rules => rules with { EcoPrograms = [.. rules.EcoPrograms.Where(x => !ended.ContainsKey(x.Key))] });
            foreach (var key in wanted.Where(x => ended.ContainsKey(x.Value.Key)).Select(x => x.Key).ToList())
                wanted.Remove(key);
        }

        foreach (var (key, track) in _tracks.Where(x => !wanted.ContainsKey(x.Key)).ToList())
        {
            _tracks.Remove(key);
            if (Return(key, track, by) is { } result)
                results[key] = result;
        }

        foreach (var (key, program) in wanted.Where(x => !_tracks.ContainsKey(x.Key)))
            results[key] = Slow(key, program, by);

        return results;

        void Want(IReadOnlyList<ProcessKey> roots, EcoProgram program)
        {
            // Чужая программа внутри, например запущенный отсюда проводник, сюда не входит
            var pending = new Stack<ProcessKey>(roots);
            while (pending.TryPop(out var key))
            {
                if (!frame.Tree.TryGet(key, out var node) || !wanted.TryAdd(key, program))
                    continue;

                foreach (var child in node.Children)
                {
                    if (!allRoots.Contains(child.Key))
                        pending.Push(child.Key);
                }
            }
        }
    }

    private ActionResult Slow(ProcessKey key, EcoProgram program, ActionInitiator? by)
    {
        var before = _modeOf(key);
        if (before == SpeedMode.Eco)
        {
            // Программа выбрала режим сама, и отнимать его потом не надо. Но если Vahter только что запустился, это мог быть
            // он сам в прошлый раз: тогда вернуть надо, иначе программа осталась бы медленной и без флажка
            var isMaybeOurs = !_hasLooked && by is null;
            _tracks[key] = new Track(program, isMaybeOurs ? SpeedMode.Auto : null);
            return ActionResult.Done;
        }

        var result = _controller.SetSpeed(key, SpeedMode.Eco, by ?? ActionInitiator.Rule(_nameOf(program)));
        _tracks[key] = new Track(program, result.Succeeded ? before ?? SpeedMode.Auto : null);
        return result;
    }

    /// <returns>null, если возвращать нечего.</returns>
    private ActionResult? Return(ProcessKey key, Track track, ActionInitiator? by)
    {
        // Режим уже другой: программа сменила его сама
        if (track.Before is not { } before || _modeOf(key) is not (null or SpeedMode.Eco))
            return null;

        return _controller.SetSpeed(key, before, by ?? ActionInitiator.Rule(_nameOf(track.Program)));
    }

    /// <param name="Program">Чей это процесс.</param>
    /// <param name="Before">Что вернуть. null: режим не наш, возвращать нечего.</param>
    private sealed record Track(EcoProgram Program, SpeedMode? Before);
}
