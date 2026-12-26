using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Vahter.Core.History;
using Vahter.Core.Tests.Journal;
using Vahter.Service.Recording;
using Vahter.Storage;
using Vahter.Tests.Shared;
using static Vahter.Service.Tests.Samples;

namespace Vahter.Service.Tests;

/// <summary>Весь сборщик с настоящей базой. Часы двигает тест, поэтому ночь проходит за миг.</summary>
public sealed class RecorderTests : IDisposable
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeRange Day = new(Start.AddHours(-12), Start.AddHours(12));

    private readonly TempFolder _folder = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Night_is_sleep_and_not_work()
    {
        var night = new TimeRange(Start.AddSeconds(60), Start.AddSeconds(60).AddHours(8));
        await using (var lab = new Lab(_folder))
        {
            lab.Events.Tell(Started(10, Start));
            lab.Pass(60);
            lab.Sleep.Ranges = [night];
            lab.Skip(night.Duration);
            lab.Pass(200);
        }

        await using var store = Open();
        var usage = await store.Usage.ReadAsync(Day, 10, Cancel);
        Assert.Equal(260 * Second, Assert.Single(usage.Rows).Running);
        Assert.Equal((260 * Second, night.Duration), (usage.RunKnown, usage.Away));

        var top = await store.Reader.GetTopAsync(Day, LoadKind.Cpu, 10, Cancel);
        Assert.Equal((Key(10), PathOf(10)), (top.Rows[0].Key, top.Rows[0].ImagePath));
        Assert.Equal(260 * 0.1, top.Rows[0].CpuTime.TotalSeconds, 1);
        Assert.Contains(new HistoryGap(night, GapReason.Away), top.Gaps);
    }

    [Fact]
    public async Task Time_without_the_service_is_a_gap()
    {
        // Журнал сна начинается раньше: значит, ночью между запусками ноутбук точно не спал
        IReadOnlyList<TimeRange> slept = [new(Start.AddDays(-2), Start.AddDays(-1))];
        await using (var lab = new Lab(_folder, slept: slept))
        {
            lab.Events.Tell(Started(10, Start));
            lab.Pass(60);
        }

        await using (var lab = new Lab(_folder, startAfter: TimeSpan.FromHours(1), slept: slept))
        {
            lab.Events.Tell(Started(10, Start.AddHours(1)));
            lab.Pass(60);
        }

        await using var store = Open();
        var gap = Assert.Single(
            (await store.Reader.GetTopAsync(new TimeRange(Start, Start.AddHours(1)), LoadKind.Cpu, 10, Cancel)).Gaps);
        Assert.Equal(GapReason.NotRunning, gap.Reason);
        Assert.InRange((gap.Range.FromUtc - Start).TotalSeconds, 55, 65);
        Assert.Equal(Start.AddHours(1), gap.Range.ToUtc);

        // Тот же процесс жив, значит работал и всё это время, и почти час до первого запуска службы.
        // А кто ещё тогда работал, неизвестно
        var usage = await store.Usage.ReadAsync(Day, 10, Cancel);
        var worked = Start.AddHours(1).AddSeconds(60) - Key(10).StartedAtUtc;
        Assert.InRange(Assert.Single(usage.Rows).Running, worked - (5 * Second), worked);
        Assert.InRange(usage.RunKnown.TotalSeconds, 115, 121);
    }

    [Fact]
    public async Task Broken_events_are_opened_again_and_the_dead_are_found()
    {
        await using (var lab = new Lab(_folder))
        {
            lab.Processes = [10, 11];
            lab.Events.Tell(Started(10, Start));
            lab.Events.Tell(Started(11, Start));
            lab.Pass(30);

            // Одиннадцатый закрылся, пока события никто не слушал: новый источник о нём не знает
            lab.Events.LostEvents = 4;
            lab.Events.Break();
            lab.WaitForLog("EventsStopped");
            Assert.Equal(4, lab.Recorder.LostEvents);
            lab.Processes = [10];
            lab.Pass(6);
            lab.WaitForSource(2);
            lab.Events.Tell(Started(10, lab.Now));
            lab.Events.LostEvents = 1;
            lab.Pass(60);

            Assert.Equal((5, ProcessEventOrigin.Etw), (lab.Recorder.LostEvents, lab.Recorder.Origin));
        }

        await using var store = Open();
        var rows = (await store.Usage.ReadAsync(Day, 10, Cancel)).Rows.ToDictionary(x => x.Program.Name, x => x.Running);
        Assert.Equal(96 * Second, rows["app10.exe"]);
        Assert.InRange(rows["app11.exe"].TotalSeconds, 30, 32);
        var gaps = (await store.Reader.GetTopAsync(new TimeRange(Start, Start.AddMinutes(2)), LoadKind.Cpu, 10, Cancel)).Gaps;
        Assert.Contains(gaps, x => x.Reason == GapReason.EventsLost);
    }

    [Fact]
    public async Task Short_process_keeps_its_path_when_the_event_is_late()
    {
        await using (var lab = new Lab(_folder))
        {
            lab.Events.Tell(Started(10, Start));
            lab.Processes = [10, 20];
            lab.Pass(5);

            // Замер уже готов, процесса уже нет, и только теперь Windows рассказала о его запуске
            lab.Processes = [10];
            lab.Events.Tell(Started(20, lab.Now));
            lab.Events.Tell(new ProcessExited(lab.Now, Key(20), 0));
            lab.Pass(30);
        }

        await using var store = Open();
        var top = await store.Reader.GetTopAsync(Day, LoadKind.Cpu, 10, Cancel);
        Assert.Equal(PathOf(20), top.Rows.Single(row => row.Key == Key(20)).ImagePath);
        Assert.Equal(35 * 0.1, top.Rows.Single(row => row.Key == Key(10)).CpuTime.TotalSeconds, 1);
    }

    [Fact]
    public async Task Unreadable_sleep_log_only_delays_the_count()
    {
        await using (var lab = new Lab(_folder, slept: null))
        {
            lab.Events.Tell(Started(10, Start));
            lab.Pass(185);
            lab.WaitForLog("UsageNotSaved");
            Assert.Empty((await lab.Store.Usage.ReadAsync(Day, 10, Cancel)).Rows);

            // Ответ приложению: то, что есть. Время без сведений о сне в нём не показано
            Assert.Empty((await lab.Recorder.Usage!.ReadAsync(Day, 10, Cancel)).Rows);

            lab.Sleep.Ranges = [];
            lab.Pass(60);
            lab.WaitForLog("UsageSavedAgain");
            Assert.Single(lab.Log, x => x == "UsageNotSaved");
            Assert.InRange((await lab.Recorder.Usage!.ReadAsync(Day, 10, Cancel)).Rows[0].Running.TotalSeconds, 244, 245);
        }

        await using var store = Open();
        Assert.Equal(245 * Second, Assert.Single((await store.Usage.ReadAsync(Day, 10, Cancel)).Rows).Running);
    }

    private HistoryStore Open() => HistoryStore.Open(_folder.PathTo("history.db"), TimeProvider.System);

    /// <summary>Ноутбук, на котором работает сборщик. Dispose это обычная остановка службы.</summary>
    private sealed class Lab : IAsyncDisposable, ILogger
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        private readonly SteppedTime _time;
        private readonly FakeSnapshots _snapshots;
        private readonly ConcurrentQueue<string> _log = new();
        private readonly List<FakeEvents> _sources = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _running;
        private int _second;

        public Lab(TempFolder folder, TimeSpan startAfter = default, IReadOnlyList<TimeRange>? slept = null)
            : this(folder, startAfter, slept, isSleepKnown: true)
        {
        }

        public Lab(TempFolder folder, IReadOnlyList<TimeRange>? slept)
            : this(folder, default, slept, isSleepKnown: false)
        {
        }

        private Lab(TempFolder folder, TimeSpan startAfter, IReadOnlyList<TimeRange>? slept, bool isSleepKnown)
        {
            _time = new SteppedTime(startAfter);
            _snapshots = new FakeSnapshots(_time);
            Sleep.Ranges = isSleepKnown ? slept ?? [] : slept;
            Show();
            Store = HistoryStore.Open(folder.PathTo("history.db"), _time);
            Recorder = new HistoryRecorder(
                Store,
                new WindowsSources
                {
                    Snapshots = _snapshots,
                    OpenEvents = OpenEvents,
                    Sleep = Sleep,
                    Memory = new FakeMemory(),
                    InterruptTime = () => _time.Now - Start,
                    Processors = 4,
                },
                _time,
                this);
            _running = Recorder.RunAsync(_stop.Token);
            WaitForSource(1);
            WaitForSnapshot(1);
        }

        public HistoryStore Store { get; }

        public HistoryRecorder Recorder { get; }

        public FakeSleep Sleep { get; } = new();

        public DateTime Now => _time.Now;

        public IReadOnlyCollection<string> Log => _log;

        /// <summary>Источник, который служба слушает сейчас.</summary>
        public FakeEvents Events
        {
            get
            {
                lock (_sources)
                    return _sources[^1];
            }
        }

        /// <summary>Кто сейчас запущен. Каждый занимает десятую часть секунды в секунду.</summary>
        public int[] Processes { get; set; } = [10];

        public void Pass(int seconds)
        {
            for (var i = 0; i < seconds; i++)
                Skip(Second);
        }

        /// <summary>Часы ушли вперёд, а служба за это время не сделала ничего.</summary>
        public void Skip(TimeSpan time)
        {
            Events.WaitUntilHeard();
            _second++;
            Show();
            var before = _snapshots.Captured;
            _time.Advance(time);
            WaitForSnapshot(before + 1);
        }

        public void WaitForSource(int count) => Wait(() =>
        {
            lock (_sources)
                return _sources.Count == count;
        });

        public void WaitForLog(string name) => Wait(() => _log.Contains(name));

        public async ValueTask DisposeAsync()
        {
            Events.WaitUntilHeard();
            await _stop.CancelAsync();
            await _running.WaitAsync(Patience, CancellationToken.None);
            await Store.DisposeAsync();
            _stop.Dispose();
        }

        void ILogger.Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _log.Enqueue(eventId.Name!);

        bool ILogger.IsEnabled(LogLevel logLevel) => true;

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        private void WaitForSnapshot(int count) => Wait(() => _snapshots.Captured >= count);

        private static void Wait(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, Patience));

        private void Show() => _snapshots.Processes = [.. Processes.Select(pid => Process(pid, cpuMs: _second * 100))];

        private (IProcessEventSource, Exception?) OpenEvents()
        {
            var source = new FakeEvents();
            lock (_sources)
                _sources.Add(source);
            return (source, null);
        }
    }
}
