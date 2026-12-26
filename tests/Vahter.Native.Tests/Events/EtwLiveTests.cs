using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing.Session;
using Vahter.Core.History;
using Vahter.Core.Processes;
using Vahter.Native.Events;

namespace Vahter.Native.Tests.Events;

/// <summary>
/// Настоящий сеанс событий Windows. Без прав администратора эти тесты пропускаются. Сеанс называется не так, как у службы,
/// чтобы не остановить её.
/// </summary>
public sealed class EtwLiveTests(ITestOutputHelper output)
{
    private const string Session = EtwEventSource.SessionName + "-Test";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Whole_tree_is_seen_once_and_with_the_same_keys_as_in_snapshots()
    {
        RequireAdministrator();
        await using var watcher = await Watcher.StartAsync();

        ProcessKey[] keys;
        ProcessKey root;
        using (var target = TestTargetProcess.Start("--children", "2"))
        {
            root = target.Key;
            keys = [root, .. target.Descendants];
            await watcher.WaitAsync(() => keys.All(x => watcher.Started(x).Any()));

            // За это время источник дважды сверился со снимком. Разойдись ключи, каждый процесс появился бы ещё раз
            await Task.Delay(EtwEventSource.CheckInterval * 2.5, Cancel);
        }

        await watcher.WaitAsync(() => keys.All(x => watcher.Exited(x).Any()));

        var exe = Path.Combine(AppContext.BaseDirectory, "Vahter.TestTarget.exe");
        foreach (var key in keys)
        {
            var started = Assert.Single(watcher.Started(key));
            Assert.Equal(exe, started.ImagePath, ignoreCase: true);
            Assert.Equal(key == root ? Environment.ProcessId : root.Pid, started.ParentPid);
            Assert.Equal(Process.GetCurrentProcess().SessionId, started.SessionId);
            var exited = Assert.Single(watcher.Exited(key));
            Assert.NotNull(exited.ExitCode);
            Assert.InRange(exited.AtUtc, key.StartedAtUtc, DateTime.UtcNow);
        }

        output.WriteLine(watcher.Report());
        Assert.Equal(0, watcher.Unreadable);
    }

    [Fact]
    public async Task Burst_of_very_short_processes_is_not_lost()
    {
        RequireAdministrator();
        await using var watcher = await Watcher.StartAsync();
        var keys = new ConcurrentBag<ProcessKey>();

        // Неизвестный аргумент: подопытный сразу выходит с ошибкой
        Parallel.For(0, 80, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = Cancel }, _ =>
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Vahter.TestTarget.exe"), "--no-such-argument")
            {
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            })!;
            keys.Add(new ProcessKey(process.Id, process.StartTime.ToFileTimeUtc()));
            process.WaitForExit();
        });

        await watcher.WaitAsync(() => keys.All(x => watcher.Started(x).Any() && watcher.Exited(x).Any()));

        // Снимок мог увидеть процесс раньше события и уже не застать его живым: путь тогда приходит со вторым рассказом
        Assert.All(keys, x => Assert.Contains(watcher.Started(x), started => started.ImagePath is not null));

        var lives = keys.Select(x => Assert.Single(watcher.Exited(x)).AtUtc - x.StartedAtUtc).Order().ToList();
        output.WriteLine($"{watcher.Report()}. Прожили от {lives[0].TotalMilliseconds:0} до {lives[^1].TotalMilliseconds:0} мс");
        Assert.Equal(0, watcher.Source.LostEvents);
    }

    [Fact]
    public async Task Leftover_session_is_replaced_and_nothing_is_left_behind()
    {
        RequireAdministrator();
        await using (var abandoned = await Watcher.StartAsync())
        {
            // Как после сбоя службы: сеанс с этим именем ещё открыт
            await using var next = await Watcher.StartAsync();
            await Assert.ThrowsAsync<IOException>(() => abandoned.Reading.WaitAsync(Patience, Cancel));

            using var target = TestTargetProcess.Start();
            await next.WaitAsync(() => next.Started(target.Key).Any());
        }

        Assert.DoesNotContain(Session, TraceEventSession.GetActiveSessionNames());
    }

    [Fact]
    public async Task With_rights_the_source_is_etw()
    {
        RequireAdministrator();
        Assert.SkipWhen(
            TraceEventSession.GetActiveSessionNames().Contains(EtwEventSource.SessionName), "Работает служба Vahter, её сеанс не трогаем");
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);

        await using (var source = ProcessEventSources.Open(snapshots, TimeProvider.System, out var refusal))
        {
            Assert.Null(refusal);
            Assert.Equal(ProcessEventOrigin.Etw, source.Origin);
        }

        Assert.DoesNotContain(EtwEventSource.SessionName, TraceEventSession.GetActiveSessionNames());
    }

    private static void RequireAdministrator() => Assert.SkipUnless(Environment.IsPrivilegedProcess, "Нужны права администратора");

    /// <summary>Читает события в фоне и запоминает их.</summary>
    private sealed class Watcher : IAsyncDisposable
    {
        private readonly NtProcessSnapshotSource _snapshots = new(TimeProvider.System);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<ProcessEvent> _events = new();
        private readonly CountingTrace _trace = new(new EtwProcessTrace(Session));

        private Watcher()
        {
            Source = new EtwEventSource(_trace, _snapshots, ImagePaths.AtStart, TimeProvider.System);
            Reading = Task.Run(async () =>
            {
                await foreach (var x in Source.ReadAllAsync(_stop.Token))
                    _events.Enqueue(x);
            });
        }

        public EtwEventSource Source { get; }

        public Task Reading { get; }

        public int Unreadable => _trace.Unreadable;

        public static async Task<Watcher> StartAsync()
        {
            var watcher = new Watcher();
            await watcher.WaitAsync(() => watcher.Started(CurrentProcessKey.Get()).Any());
            return watcher;
        }

        public IEnumerable<ProcessStarted> Started(ProcessKey key) => _events.OfType<ProcessStarted>().Where(x => x.Key == key);

        public IEnumerable<ProcessExited> Exited(ProcessKey key) => _events.OfType<ProcessExited>().Where(x => x.Key == key);

        public async Task WaitAsync(Func<bool> condition)
        {
            for (var watch = Stopwatch.StartNew(); !condition(); await Task.Delay(50, Cancel))
                Assert.True(watch.Elapsed < Patience, $"Не дождались. {Report()}");
        }

        public string Report() =>
            $"Событий {_events.Count}, потеряно {Source.LostEvents}, не разобрано {Unreadable}, виды: {string.Join(", ", _trace.Kinds.Order())}";

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await Source.DisposeAsync();
            await ((Task)Reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _snapshots.Dispose();
            _stop.Dispose();
        }
    }

    /// <summary>Настоящий сеанс, который заодно считает, какие версии событий пришли и все ли читаются.</summary>
    private sealed class CountingTrace(IProcessTrace trace) : IProcessTrace
    {
        private readonly ConcurrentDictionary<string, int> _kinds = new();
        private int _unreadable;

        public long LostEvents => trace.LostEvents;

        public int Unreadable => Volatile.Read(ref _unreadable);

        public IEnumerable<string> Kinds => _kinds.Select(x => $"{x.Key} x{x.Value}");

        public void Run(Action<int, int, byte[]> onEvent) => trace.Run((id, version, data) =>
        {
            _kinds.AddOrUpdate($"{id}/v{version}", 1, static (_, count) => count + 1);
            if (id == KernelProcessEvents.StartId && KernelProcessEvents.ReadStart(version, data) is null
                || id == KernelProcessEvents.StopId && KernelProcessEvents.ReadStop(version, data) is null)
            {
                Interlocked.Increment(ref _unreadable);
            }

            onEvent(id, version, data);
        });

        public void Dispose() => trace.Dispose();
    }
}
