using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Monitoring;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Tree;
using Vahter.Core.Usage;

namespace Vahter.Core.Rules;

/// <summary>
/// Запрет запуска: закрывает новый запуск программы, которую человек запретил. Сразу, без минуты на отмену: терять в только
/// что открытой программе нечего. Windows при этом не меняется, поэтому программа успевает появиться до следующего кадра.
/// </summary>
/// <remarks>
/// Кто уже работал, когда запрет включили или когда запустился Vahter, того не трогает: там может быть несохранённое.
/// </remarks>
public sealed class LaunchGuard : IAsyncDisposable
{
    /// <summary>
    /// Программу может раз за разом открывать другая. Закрывать её надо каждый раз, а говорить об этом нет: действия и так
    /// есть в журнале.
    /// </summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Кадров могло не быть: сон, сбой сбора. Кто за это время успел поработать дольше, у того уже есть что терять.
    /// </summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(1);

    private readonly IProcessMonitor _monitor;
    private readonly IProcessDescriber _describer;
    private readonly IRuleStore _rules;
    private readonly IRuleLog _log;
    private readonly IProcessController _controller;
    private readonly IProtectionPolicy _policy;
    private readonly SystemFolders _folders;
    private readonly Func<BanRule, string> _nameOf;
    private readonly TimeProvider _time;

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Program, RuleStep Step), long> _toldAt = [];
    private Task _closing = Task.CompletedTask;
    private bool _disposed;

    // Только для потока, который приносит кадры. null: запретов не было, и кто уже работает, неизвестно
    private ProcessTree? _before;

    /// <param name="monitor">Откуда кадры.</param>
    /// <param name="describer">Пути к файлам.</param>
    /// <param name="rules">Что запрещено.</param>
    /// <param name="log">Записи правил.</param>
    /// <param name="controller">Действия с той же строгой политикой, что и <paramref name="policy"/>, и без службы.</param>
    /// <param name="policy">Можно ли программу закрывать без вопросов.</param>
    /// <param name="context">Где лежит Windows: её программы запретить нельзя.</param>
    /// <param name="nameOf">Как назвать правило в журнале действий.</param>
    /// <param name="time">Часы.</param>
    public LaunchGuard(
        IProcessMonitor monitor,
        IProcessDescriber describer,
        IRuleStore rules,
        IRuleLog log,
        IProcessController controller,
        IProtectionPolicy policy,
        ProtectionContext context,
        Func<BanRule, string> nameOf,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        _monitor = monitor;
        _describer = describer;
        _rules = rules;
        _log = log;
        _controller = controller;
        _policy = policy;
        _folders = new SystemFolders(context);
        _nameOf = nameOf;
        _time = time;
        _monitor.FrameReady += OnFrame;
    }

    /// <summary>Запрещённую программу закрыли или не смогли. Запись об этом уже сделана. Приходит из фонового потока.</summary>
    public event Action<RuleTrigger>? Finished;

    /// <summary>Есть ли что стеречь. Тогда кадры нужны часто, даже когда окна на экране нет.</summary>
    public bool IsNeeded => _rules.Get().Bans.Any(ban => ban.IsOn);

    /// <summary>Начатые закрытия.</summary>
    internal Task Closing
    {
        get
        {
            lock (_gate)
                return _closing;
        }
    }

    /// <summary>Открывает процессы, поэтому не из потока интерфейса.</summary>
    /// <returns>Почему программу запретить нельзя. null: можно.</returns>
    public RefusalReason? FindObstacle(UsageProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);

        if (IsPartOfWindows(program.Path))
            return RefusalReason.PartOfWindows;
        if (_monitor.LastFrame is not { } frame)
            return null;

        // Закрыть её Vahter всё равно не сможет, и запрет только обещал бы
        foreach (var node in frame.Tree.All)
        {
            if (Identify(node)?.Key == program.Key && _policy.Check(node.Key, ProcessAction.KillTree) is { Allowed: false } verdict)
                return verdict.Reason;
        }

        return null;
    }

    /// <summary>Больше никого не закроет. Начатое доводится до конца.</summary>
    public async ValueTask DisposeAsync()
    {
        _monitor.FrameReady -= OnFrame;
        lock (_gate)
            _disposed = true;

        await Closing.ConfigureAwait(false);
    }

    private bool IsPartOfWindows(string path) => ImagePath.Normalize(path) is not { } normal || _folders.IsWindows(normal);

    /// <summary>null у node, java и cmd: под этими именами работают разные программы, и запретить их нельзя.</summary>
    private UsageProgram? Identify(ProcessNode node) => ProgramAggregator.IsShellOrRuntime(node.Sample.ImageName)
        ? null
        : ProgramIdentity.FromPath(_describer.Describe(node.Key).ImagePath);

    private void OnFrame(MonitorFrame frame)
    {
        var bans = _rules.Get().Bans.Where(ban => ban.IsOn).ToList();
        if (bans.Count == 0)
        {
            _before = null;
            return;
        }

        var before = _before;
        _before = frame.Tree;
        if (before is null)
            return;

        foreach (var node in frame.Tree.All)
        {
            if (before.Contains(node.Key)
                || frame.CapturedAtUtc - node.Key.StartedAtUtc > MaxAge
                || Identify(node) is not { } program
                || bans.Find(ban => ban.Program.Key == program.Key) is not { } ban
                || IsPartOfWindows(program.Path)
                || IsInsideItself(node, program.Key))
            {
                continue;
            }

            Close(ban, program, node);
        }
    }

    /// <summary>
    /// Браузер на каждую вкладку запускает сам себя. Если он открыт с разрешения, это не новый запуск, а если без, его закроют
    /// вместе со всем деревом.
    /// </summary>
    private bool IsInsideItself(ProcessNode node, string key)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        {
            if (Identify(parent)?.Key == key)
                return true;
        }

        return false;
    }

    private void Close(BanRule ban, UsageProgram program, ProcessNode node)
    {
        var parent = node.Parent?.Sample.ImageName;
        var record = new RuleTrigger
        {
            AtUtc = _time.GetUtcNow().UtcDateTime,
            ProgramName = program.Name,
            ProgramPath = program.Path,
            PrivateBytes = node.Subtree.PrivateBytes,
            WorkingSetBytes = node.Subtree.WorkingSetBytes,
            Reaction = RuleReaction.Close,
            Launch = new LaunchNote { StartedBy = parent is null || ProgramAggregator.IsLauncher(parent) ? null : parent },
        };

        lock (_gate)
        {
            if (_disposed)
                return;

            // Не здесь: закрытие ждёт Windows, а этот поток приносит кадры всему окну
            _closing = Task.WhenAll(_closing, Task.Run(() =>
            {
                var tree = _controller.KillTree(node.Key, ActionInitiator.Rule(_nameOf(ban)));

                // Закрылась сама раньше, чем до неё дошло: рассказывать не о чем
                if (tree.Root.Outcome != ActionOutcome.AlreadyExited)
                    Tell(ban, record with { Step = RuleCloser.Sum([tree]) });
            }));
        }
    }

    private void Tell(BanRule ban, RuleTrigger record)
    {
        lock (_gate)
        {
            var (key, now) = ((ban.Program.Key, record.Step), _time.GetTimestamp());
            if (_toldAt.TryGetValue(key, out var last) && _time.GetElapsedTime(last, now) < Quiet)
                return;

            _toldAt[key] = now;
        }

        _log.Write(record);
        Finished?.Invoke(record);
    }
}
