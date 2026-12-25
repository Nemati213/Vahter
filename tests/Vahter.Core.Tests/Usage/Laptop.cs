using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Core.Usage;

namespace Vahter.Core.Tests.Usage;

/// <summary>Ноутбук со службой: часы идут, когда скажет тест, а записанное складывается, как в базе.</summary>
internal sealed class Laptop
{
    public const int Session = 1;

    private static readonly TimeSpan Step = TimeSpan.FromSeconds(5);

    private readonly Dictionary<DateTime, UsageQuarter> _saved = [];
    private readonly List<TimeRange> _sleep = [];
    private readonly HashSet<ProcessKey> _running = [];
    private readonly Dictionary<ProcessKey, string?> _paths = [];
    private TimeSpan _interrupt = TimeSpan.FromHours(1);
    private int _lastPid;

    public Laptop(DateTime now, UsageProgress? progress = null, DateTime? sleepKnownSince = null)
    {
        Now = now;
        Progress = progress ?? new UsageProgress(null, null);
        Counter = new UsageCounter(Progress, sleepKnownSince);
        Tick();
    }

    public UsageCounter Counter { get; private set; }

    public DateTime Now { get; private set; }

    public UsageProgress Progress { get; private set; }

    public Totals Saved => new(_saved.Values);

    public void Work(TimeSpan time)
    {
        for (var end = Now + time; Now < end;)
        {
            Pass(end - Now < Step ? end - Now : Step);
            Tick();
        }
    }

    public void WorkUntil(DateTime utc) => Work(utc - Now);

    /// <summary>Время идёт, а служба стоит.</summary>
    public void Freeze(TimeSpan time)
    {
        Pass(time);
        Tick();
    }

    /// <summary>Ноутбук спит, служба вместе с ним. Запись в журнале появляется сразу.</summary>
    public void Sleep(TimeSpan time)
    {
        WriteSleep(Now, Now + time);
        Freeze(time);
    }

    public void WriteSleep(DateTime from, DateTime to) => _sleep.Add(new TimeRange(from, to));

    public void SetClock(DateTime utc)
    {
        Now = utc;
        Tick();
    }

    /// <summary>Служба упала и поднялась: помнит только то, что записано.</summary>
    public void Restart(TimeSpan downtime, DateTime? sleepKnownSince, params ProcessKey[] exitedMeanwhile)
    {
        Pass(downtime);
        _running.ExceptWith(exitedMeanwhile);
        Counter = new UsageCounter(Progress, sleepKnownSince);
        Tick();
        foreach (var key in _running)
            Counter.Add(Started(key, _paths[key]));
    }

    public ProcessKey Start(string? path, DateTime? createdUtc = null, int session = Session)
    {
        var key = new ProcessKey(++_lastPid, (createdUtc ?? Now).ToFileTimeUtc());
        _running.Add(key);
        _paths.Add(key, path);
        Counter.Add(Started(key, path, session));
        return key;
    }

    public ProcessStarted Started(ProcessKey key, string? path, int session = Session) =>
        new(Now, key, 0, session, Path.GetFileName(path) ?? "?", path);

    public void Exit(ProcessKey key)
    {
        _running.Remove(key);
        Counter.Add(new ProcessExited(Now, key, 0));
    }

    /// <summary>Окно было активным последние столько времени.</summary>
    public int Focus(ProcessKey? key, TimeSpan time) => Focus(key, Now - time, Now);

    public int Focus(ProcessKey? key, DateTime from, DateTime to) =>
        Counter.AddFocus([new FocusInterval(from, to, key)], Session, Now);

    /// <summary>Обычная запись раз в минуту.</summary>
    public void Save() => Save(Now - UsageCounter.Lag);

    public void SaveAll() => Save(Now);

    public void Save(DateTime until)
    {
        var addition = Counter.Take(until, SleepSince(Counter.SleepSinceUtc));
        Progress = addition.Progress;
        foreach (var quarter in addition.Quarters)
            _saved[quarter.StartUtc] = _saved.TryGetValue(quarter.StartUtc, out var old) ? Totals.Sum(old, quarter) : quarter;
        Saved.AssertHonest();
    }

    public Totals Peek() => new(Counter.Peek(SleepSince(Counter.SleepSinceUtc)));

    private TimeRange[] SleepSince(DateTime utc) => [.. _sleep.Where(x => x.ToUtc > utc)];

    private void Pass(TimeSpan time)
    {
        Now += time;
        _interrupt += time;
    }

    private void Tick() => Counter.Tick(Now, _interrupt);
}

/// <summary>Сложенные четверти часа.</summary>
internal sealed class Totals(IEnumerable<UsageQuarter> quarters)
{
    private readonly List<UsageQuarter> _quarters = [.. quarters.OrderBy(x => x.StartUtc)];

    public TimeSpan RunKnown => new(_quarters.Sum(x => x.RunKnown.Ticks));

    public TimeSpan FocusKnown => new(_quarters.Sum(x => x.FocusKnown.Ticks));

    public TimeSpan Away => new(_quarters.Sum(x => x.Away.Ticks));

    public IReadOnlyList<UsageQuarter> Quarters => _quarters;

    public IEnumerable<UsageProgram> Programs => _quarters.SelectMany(x => x.Programs).Select(x => x.Program).Distinct();

    public TimeSpan Running(string path) => Sum(path, x => x.Running);

    public TimeSpan Active(string path) => Sum(path, x => x.Active);

    public Totals In(TimeRange range) => new(_quarters.Where(x => x.StartUtc >= range.FromUtc && x.StartUtc < range.ToUtc));

    public static UsageQuarter Sum(UsageQuarter a, UsageQuarter b) => new(
        a.StartUtc,
        [.. a.Programs.Concat(b.Programs)
            .GroupBy(x => x.Program.Key)
            .Select(x => new ProgramTime(x.Last().Program, new(x.Sum(y => y.Running.Ticks)), new(x.Sum(y => y.Active.Ticks))))],
        a.RunKnown + b.RunKnown,
        a.FocusKnown + b.FocusKnown,
        a.Away + b.Away);

    /// <summary>Числа, которых не может быть ни при каких событиях.</summary>
    public void AssertHonest()
    {
        var quarter = TimeSpan.FromMinutes(15);
        foreach (var x in _quarters)
        {
            Assert.Equal(DateTimeKind.Utc, x.StartUtc.Kind);
            Assert.Equal(0, x.StartUtc.Ticks % quarter.Ticks);
            Assert.True(x.RunKnown + x.Away <= quarter, $"{x.StartUtc}: известно {x.RunKnown}, сон {x.Away}");
            Assert.True(x.FocusKnown + x.Away <= quarter, $"{x.StartUtc}: окно известно {x.FocusKnown}, сон {x.Away}");
            Assert.True(x.Programs.Sum(y => y.Active.Ticks) <= x.FocusKnown.Ticks, $"{x.StartUtc}: активны дольше, чем известно");
            foreach (var program in x.Programs)
            {
                Assert.True(program.Running + x.Away <= quarter, $"{x.StartUtc}: {program}, сон {x.Away}");
                Assert.True(program.Active <= program.Running, $"{x.StartUtc}: {program}");
            }
        }
    }

    private TimeSpan Sum(string path, Func<ProgramTime, TimeSpan> of)
    {
        var key = ProgramIdentity.FromPath(path)!.Key;
        return new(_quarters.SelectMany(x => x.Programs).Where(x => x.Program.Key == key).Sum(x => of(x).Ticks));
    }
}
