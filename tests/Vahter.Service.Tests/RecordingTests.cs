using Vahter.Core.History;
using Vahter.Core.Memory;
using Vahter.Core.Processes;
using Vahter.Core.Programs;
using Vahter.Core.Tree;
using Vahter.Service.Recording;
using Vahter.Storage;
using Vahter.Tests.Shared;
using static Vahter.Service.Tests.Samples;

namespace Vahter.Service.Tests;

/// <summary>Части сборщика по отдельности. Время и снимки придумывает тест.</summary>
public sealed class RecordingTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private readonly SteppedTime _time = new();
    private readonly LoadMeter _meter;
    private long _seconds;

    public RecordingTests() => _meter = new LoadMeter(processors: 4, key => PathOf(key.Pid), new Clock());

    [Fact]
    public void Five_seconds_become_one_batch()
    {
        // Первый снимок только точка отсчёта: сколько процесс работал до него, неизвестно
        Assert.Null(Add(Process(10, cpuMs: 60_000, parent: 9), Process(9), Process(11)));
        for (var i = 1; i < 5; i++)
            Assert.Null(Add(Process(10, cpuMs: 60_000 + (i * 100), read: i * 1000, parent: 9), Process(9), Process(11)));

        // За последнюю секунду две секунды процессора из четырёх возможных
        var batch = Add(Process(10, cpuMs: 62_400, memoryMB: 50, read: 5000, parent: 9), Process(9), Process(11))!;

        Assert.Equal(new TimeRange(Start, Start + (5 * Second)), batch.Range);
        var load = Assert.Single(batch.Items);
        Assert.Equal((Key(10), Key(9), "app10.exe", PathOf(10)), (load.Key, load.Parent, load.ImageName, load.ImagePath));
        Assert.Equal(TimeSpan.FromMilliseconds(2400), load.CpuTime);
        Assert.Equal(50, load.PeakCpuPercent, 3);
        Assert.Equal((50L << 20, 25L << 20, 5000L, 0L), (load.PrivateBytes, load.WorkingSetBytes, load.ReadBytes, load.WriteBytes));
    }

    [Fact]
    public void Work_of_newborn_and_dead_processes_is_not_lost()
    {
        Add(Process(10));
        Add(Process(10), Process(20, cpuMs: 300));
        Add(Process(10), Process(20, cpuMs: 400));
        Add(Process(10));
        Add(Process(10));
        var batch = Add(Process(10))!;

        var load = Assert.Single(batch.Items);
        Assert.Equal((Key(20), TimeSpan.FromMilliseconds(400)), (load.Key, load.CpuTime));

        // В следующий замер закрывшийся уже не попадает
        Assert.Null(Rest(Process(10)));
    }

    [Theory]
    [InlineData(49, 10, 0, false)]
    [InlineData(50, 10, 0, true)]
    [InlineData(0, 11, 0, true)]
    [InlineData(0, 9, 0, true)]
    [InlineData(0, 10, 65_535, false)]
    [InlineData(0, 10, 65_536, true)]
    public void Only_noticeable_work_is_written(double cpuMs, long memoryMB, long read, bool written)
    {
        Add(Process(10));

        Assert.Equal(written, Rest(Process(10, cpuMs, memoryMB, read)) is not null);
    }

    [Fact]
    public void Large_sleeping_process_is_written_once_a_minute()
    {
        Add(Process(10, memoryMB: 4000), Process(11, memoryMB: 50));
        var batches = Enumerable.Range(0, 24).Select(_ => Rest(Process(10, memoryMB: 4000), Process(11, memoryMB: 50))).ToList();

        // Две минуты: по одному замеру на каждую
        Assert.Equal(2, batches.Count(x => x is not null));
        Assert.All(batches.OfType<LoadBatch>(), x => Assert.Equal(Key(10), Assert.Single(x.Items).Key));
    }

    [Fact]
    public void Parent_with_a_reused_pid_is_not_a_parent()
    {
        var younger = Process(9) with { Key = Key(11) with { Pid = 9 } };
        Add(younger, Process(10, parent: 9));

        Assert.Null(Rest(younger, Process(10, cpuMs: 500, parent: 9))!.Items[0].Parent);
    }

    [Fact]
    public void Sleep_cuts_the_batch_and_leaves_a_pause()
    {
        Add(Process(10));
        Add(Process(10, cpuMs: 200));
        _seconds += 3600;

        var batch = _meter.Add(Snapshot(Process(10, cpuMs: 90_000)), out var pause)!;

        Assert.Equal(new TimeRange(Start, Start + Second), batch.Range);
        Assert.Equal(TimeSpan.FromMilliseconds(200), Assert.Single(batch.Items).CpuTime);
        Assert.Equal(new TimeRange(Start + Second, Start + (3602 * Second)), pause);

        // Работа во сне никуда не записана, счёт начался заново
        _seconds++;
        Assert.Equal(TimeSpan.FromMilliseconds(100), Assert.Single(Rest(Process(10, cpuMs: 90_100))!.Items).CpuTime);
    }

    [Fact]
    public void Clock_moved_back_is_not_a_pause()
    {
        Add(Process(10));
        Add(Process(10, cpuMs: 200));
        _seconds -= 1800;

        Assert.NotNull(_meter.Add(Snapshot(Process(10, cpuMs: 300)), out var pause));
        Assert.Null(pause);
    }

    [Fact]
    public void Exit_nobody_told_about_is_found()
    {
        var registry = new ProcessRegistry();
        registry.Add(Started(10, _time.Now));
        registry.Add(Started(11, _time.Now));
        Assert.Equal(PathOf(10), registry.PathOf(Key(10)));
        Assert.Empty(registry.Check(Snapshot(Process(10), Process(11))));

        var gone = Now + Second;
        for (var i = 0; i < 15; i++)
        {
            _seconds++;
            Assert.Empty(registry.Check(Snapshot(Process(11))));
        }

        _seconds++;
        Assert.Equal(new ProcessExited(gone, Key(10), null), Assert.Single(registry.Check(Snapshot(Process(11)))));

        // Второй раз о нём не говорим, а путь ещё нужен последнему замеру
        Assert.Empty(registry.Check(Snapshot(Process(11))));
        Assert.Equal(PathOf(10), registry.PathOf(Key(10)));
        _seconds += 60;
        registry.Check(Snapshot(Process(11)));
        Assert.Null(registry.PathOf(Key(10)));
        Assert.Equal(PathOf(11), registry.PathOf(Key(11)));
    }

    [Fact]
    public void Process_told_about_or_seen_again_is_not_lost()
    {
        var registry = new ProcessRegistry();
        registry.Add(Started(10, _time.Now));
        registry.Add(Started(11, _time.Now));
        registry.Remove(new ProcessExited(Now, Key(10), 0));
        for (var i = 0; i < 60; i++)
        {
            _seconds++;

            // Событие обогнало снимок: иногда процесса в нём ещё нет
            Assert.Empty(registry.Check(i % 10 == 0 ? Snapshot(Process(11)) : Snapshot()));
        }
    }

    [Fact]
    public void Snapshot_is_taken_once_for_two()
    {
        var source = new FakeSnapshots(_time);
        var shared = new SharedSnapshots(source, _time);
        var recent = shared.Recent;

        var first = shared.Capture();
        Assert.Same(first, recent.Capture());
        Assert.NotSame(first, shared.Capture());
        Assert.Equal(2, source.Captured);

        // Нагрузка остановилась: события снимают сами
        using var timer = _time.CreateTimer(_ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(SharedSnapshots.MaxAge, Timeout.InfiniteTimeSpan);
        _time.Advance(SharedSnapshots.MaxAge + Second);
        recent.Capture();
        Assert.Equal(3, source.Captured);
    }

    [Fact]
    public async Task Gap_waits_for_the_sleep_log_to_speak()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"Vahter.Tests.{Guid.NewGuid():N}");
        var sleep = new FakeSleep { Ranges = null };
        await using (var store = HistoryStore.Open(Path.Combine(folder, "history.db"), _time))
        {
            store.Writer.Enqueue(new LoadBatch(new TimeRange(Start.AddSeconds(-5), Start), [Load()]));
            var gaps = new GapLog(store.Writer, sleep);
            gaps.Add(new TimeRange(Start, Start.AddMinutes(1)));

            // Рано, потом журнал не читается. Пробел не потерян
            await gaps.SaveAsync(Start.AddSeconds(59), TestContext.Current.CancellationToken);
            await gaps.SaveAsync(Start.AddHours(1), TestContext.Current.CancellationToken);
            sleep.Ranges = [new TimeRange(Start, Start.AddMinutes(1))];
            await gaps.SaveAsync(Start.AddHours(1), TestContext.Current.CancellationToken);
            await gaps.SaveAsync(Start.AddHours(1), TestContext.Current.CancellationToken);
        }

        await using (var store = HistoryStore.Open(Path.Combine(folder, "history.db"), _time))
        {
            var top = await store.Reader.GetTopAsync(
                new TimeRange(Start, Start.AddMinutes(1)), LoadKind.Cpu, 1, TestContext.Current.CancellationToken);
            Assert.Equal([new HistoryGap(new TimeRange(Start, Start.AddMinutes(1)), GapReason.Away)], top.Gaps);
        }

        Directory.Delete(folder, recursive: true);

        static ProcessLoad Load() => new()
        {
            Key = Key(10),
            ImageName = "a.exe",
            CpuTime = Second,
            PeakCpuPercent = 1,
            PrivateBytes = 1,
            WorkingSetBytes = 1,
            ReadBytes = 0,
            WriteBytes = 0,
        };
    }

    [Fact]
    public void Shortage_is_told_once_with_the_culprits()
    {
        var memory = new FakeMemory();
        var trees = new ProcessTreeBuilder(_time, 4);
        var programs = new ProgramAggregator(key => PathOf(key.Pid));
        var watch = new MemoryWatch(
            memory, new MemoryPressureEvaluator(_time, new MemoryPressureThresholds()), x => programs.Aggregate(trees.Build(null, x)));
        var snapshot = Snapshot(Process(10, memoryMB: 9000), Process(11, memoryMB: 100));
        Assert.Null(watch.Check(snapshot));

        memory.Free = FakeMemory.Gigabyte;
        var low = watch.Check(snapshot)!;
        Assert.Equal((FakeMemory.Gigabyte, 10 * FakeMemory.Gigabyte), (low.AvailablePhysical, low.CommitTotal));
        Assert.Equal(["app10.exe", "app11.exe"], low.Culprits.Select(x => x.ImageName));
        Assert.Equal(4500L << 20, low.Culprits[0].Bytes);
        Assert.Null(watch.Check(snapshot));

        // Стало ещё хуже: новое событие. Стало легче: молчим
        memory.Free = FakeMemory.Gigabyte / 4;
        Assert.NotNull(watch.Check(snapshot));
        memory.Free = 8 * FakeMemory.Gigabyte;
        Assert.Null(watch.Check(snapshot));
        memory.Free = FakeMemory.Gigabyte;
        Assert.NotNull(watch.Check(snapshot));
    }

    [Fact]
    public void Gap_is_split_by_sleep()
    {
        TimeRange Range(int from, int to) => new(Start.AddMinutes(from), Start.AddMinutes(to));

        Assert.Equal(
            [
                new HistoryGap(Range(10, 20), GapReason.NotRunning),
                new HistoryGap(Range(20, 30), GapReason.Away),
                new HistoryGap(Range(30, 40), GapReason.NotRunning),
                new HistoryGap(Range(40, 50), GapReason.Away),
            ],
            GapLog.Explain(Range(10, 50), [Range(0, 5), Range(20, 30), Range(40, 90)]));
        Assert.Equal([new HistoryGap(Range(10, 50), GapReason.Away)], GapLog.Explain(Range(10, 50), [Range(0, 90)]));
        Assert.Equal([new HistoryGap(Range(10, 50), GapReason.NotRunning)], GapLog.Explain(Range(10, 50), []));
    }

    [Fact]
    public void Recent_minutes_are_added_to_the_stored_ones()
    {
        static UsageProgram Program(string name) => new(name, name, name);
        static ProgramTime Time(string name, int run, int active) => new(Program(name), TimeSpan.FromMinutes(run), TimeSpan.FromMinutes(active));
        static UsageQuarter Quarter(DateTime at, params ProgramTime[] programs) =>
            new(at, programs, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));

        var stored = new UsageReport(
            [new(Program("a"), TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(20), true), new(Program("b"), TimeSpan.FromMinutes(60), TimeSpan.Zero, false)],
            0, TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(20), TimeSpan.Zero);
        var range = new TimeRange(Start, Start.AddHours(1));

        var report = UsageRecorder.Merge(
            stored,
            [
                Quarter(Start.AddMinutes(-15), Time("a", 15, 15)),
                Quarter(Start, Time("b", 10, 30)),
                Quarter(Start.AddMinutes(45), Time("c", 5, 0), Time("a", 5, 0)),
                Quarter(Start.AddHours(1), Time("a", 15, 15)),
            ],
            range,
            limit: 2);

        Assert.Equal(
            [
                new UsageRow(Program("b"), TimeSpan.FromMinutes(70), TimeSpan.FromMinutes(30), true),
                new UsageRow(Program("a"), TimeSpan.FromMinutes(65), TimeSpan.FromMinutes(20), true),
            ],
            report.Rows);
        Assert.Equal((1, 80, 30, 2), (report.Omitted, report.RunKnown.TotalMinutes, report.FocusKnown.TotalMinutes, report.Away.TotalMinutes));
    }

    [Fact]
    public async Task Failed_write_neither_loses_nor_doubles_the_time()
    {
        var store = new FailingStore();
        using var usage = await UsageRecorder.OpenAsync(store, new FakeSleep(), TestContext.Current.CancellationToken);
        usage.Tick(Start, TimeSpan.Zero);
        usage.Add(Started(10, Start));
        await Work(60);

        store.Fails = true;
        Assert.False(await usage.SaveAsync(Now, TestContext.Current.CancellationToken));
        await Work(60);
        Assert.False(await usage.SaveAsync(Now, TestContext.Current.CancellationToken));

        // На диске пусто, а приложение видит всё
        Assert.Equal(TimeSpan.Zero, store.Running);
        Assert.Equal(120 * Second, await RunningAsync());

        store.Fails = false;
        Assert.True(await usage.SaveAsync(Now, TestContext.Current.CancellationToken));
        Assert.Equal(120 * Second, store.Running);
        Assert.Equal(120 * Second, await RunningAsync());

        async Task Work(int seconds)
        {
            for (var i = 0; i < seconds; i++)
                usage.Tick(Start.AddSeconds(++_seconds), TimeSpan.FromSeconds(_seconds));
            Assert.Equal(_seconds * Second, await RunningAsync());
        }

        async Task<TimeSpan> RunningAsync() =>
            (await usage.ReadAsync(new TimeRange(Start, Start.AddHours(1)), 10, TestContext.Current.CancellationToken)).Rows[0].Running;
    }

    private DateTime Now => Start.AddSeconds(_seconds);

    private ProcessSnapshot Snapshot(params ProcessSample[] processes) => new(Now, _seconds, processes);

    /// <summary>Снимок и секунда после него.</summary>
    private LoadBatch? Add(params ProcessSample[] processes)
    {
        var batch = _meter.Add(Snapshot(processes), out var pause);
        Assert.Null(pause);
        _seconds++;
        return batch;
    }

    /// <summary>Пять одинаковых снимков подряд.</summary>
    private LoadBatch? Rest(params ProcessSample[] processes) =>
        Enumerable.Range(0, 5).Select(_ => Add(processes)).ToList().SingleOrDefault(x => x is not null);

    /// <summary>Диск, который иногда не принимает запись.</summary>
    private sealed class FailingStore : IUsageStore
    {
        private readonly List<UsageQuarter> _quarters = [];

        public bool Fails { get; set; }

        public TimeSpan Running => new(_quarters.SelectMany(x => x.Programs).Sum(x => x.Running.Ticks));

        public Task<UsageProgress> GetProgressAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new UsageProgress(null, null));

        public Task AddAsync(IReadOnlyList<UsageQuarter> quarters, UsageProgress progress, CancellationToken cancellationToken)
        {
            if (Fails)
                return Task.FromException(new IOException("Диск занят"));
            _quarters.AddRange(quarters);
            return Task.CompletedTask;
        }

        public Task<UsageReport> ReadAsync(TimeRange range, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(UsageRecorder.Merge(
                new UsageReport([], 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero), _quarters, range, limit));
    }

    /// <summary>Монотонные часы, где одна метка это одна секунда.</summary>
    private sealed class Clock : TimeProvider
    {
        public override long TimestampFrequency => 1;
    }
}
