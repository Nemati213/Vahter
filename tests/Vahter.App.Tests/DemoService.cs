using System.Collections.Concurrent;
using System.IO;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;

namespace Vahter.App.Tests;

/// <summary>
/// Служба с выдуманной историей: настоящая без установки приложению не отвечает. Одно и то же время даёт одни и те же
/// цифры: Chrome работает волнами, игра идёт один раз, ночью ноутбук спит.
/// </summary>
internal sealed class DemoService : IServiceClient
{
    /// <summary>Не null: служба на всё отвечает этой ошибкой.</summary>
    public ServiceError? Error { get; set; }

    public bool ActionsEnabled { get; set; }

    public HistoryState State { get; set; } = HistoryState.Ready;

    /// <summary>По каким часам служба знает, что ещё не наступило.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Какую долю времени приложение было открыто и рассказывало об активном окне.</summary>
    public double FocusShare { get; set; } = 0.9;

    /// <summary>Не null: такой ответ о времени работы вместо выдуманного.</summary>
    public UsageReport? Report { get; set; }

    /// <summary>Чего служба ждёт, прежде чем ответить на следующие запросы.</summary>
    public Task? Before { get; set; }

    public ConcurrentQueue<ServiceRequest> Requests { get; } = [];

    public static ProcessKey Chrome { get; } = Key(8844);

    public static ProcessKey Game { get; } = Key(15320);

    public static ProcessKey Defender { get; } = Key(4120);

    public async Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancellationToken)
    {
        var before = Before;
        Requests.Enqueue(request);
        if (before is not null)
            await before;

        return Error is { } error ? new ErrorResponse(request.Id, error) : request switch
        {
            GetStatusRequest => new StatusResponse(request.Id, new ServiceStatus(
                Key(1).StartedAtUtc, ProcessEventOrigin.Etw, LostEvents: 0, ActionsEnabled, State, HistoryBytes: 13_000_000)),
            GetTopConsumersRequest x => new TopConsumersResponse(x.Id, new TopConsumers(Rows(x), GapsIn(x.Range, TimeSpan.FromMinutes(1)))),
            GetProcessHistoryRequest x => new ProcessHistoryResponse(x.Id, History(x.Key, x.Range)),
            GetMemoryEventsRequest x => new MemoryEventsResponse(x.Id, [.. Shortages(x.Range)]),
            GetUsageRequest x => new UsageResponse(x.Id, Report ?? Usage(x.Range)),
            _ => new ErrorResponse(request.Id, ServiceError.BadRequest),
        };
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static ProcessKey Key(int pid) => new(pid, new DateTime(2026, 12, 20, 6, 0, 0, DateTimeKind.Utc).AddSeconds(pid).ToFileTimeUtc());

    private static IReadOnlyList<ConsumerRow> Rows(GetTopConsumersRequest request)
    {
        var rows = new[]
        {
            (Key: Chrome, Name: "chrome.exe", Path: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
            (Key: Game, Name: "game.exe", Path: @"D:\Games\Example\game.exe"),
            (Key: Defender, Name: "MsMpEng.exe", Path: @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe"),
            (Key: Key(9012), Name: "Telegram.exe", Path: @"C:\Apps\Telegram.exe"),
            (Key: Key(7768), Name: "explorer.exe", Path: @"C:\Windows\explorer.exe"),
            (Key: Key(2304), Name: "SearchIndexer.exe", Path: @"C:\Windows\System32\SearchIndexer.exe"),
        }.Select(process =>
        {
            var history = History(process.Key, request.Range);
            return new ConsumerRow(
                process.Key,
                process.Name,
                process.Path,
                TimeSpan.FromSeconds(history.Points.Sum(point => point.CpuPercent / 100 * 16 * history.Step.TotalSeconds)),
                history.Points.Select(point => point.PrivateBytes).DefaultIfEmpty().Max(),
                history.Points.Select(point => point.WorkingSetBytes).DefaultIfEmpty().Max(),
                history.Points.Sum(point => point.ReadBytes),
                history.Points.Sum(point => point.WriteBytes));
        }).Where(row => row.PeakPrivateBytes > 0);

        return
        [
            .. rows.OrderByDescending(row => request.By switch
            {
                LoadKind.Cpu => row.CpuTime.Ticks,
                LoadKind.Memory => row.PeakPrivateBytes,
                _ => row.ReadBytes + row.WriteBytes,
            }).Take(request.Limit),
        ];
    }

    private UsageReport Usage(TimeRange range)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        var passed = range with { ToUtc = range.ToUtc < now ? range.ToUtc : now };
        var gaps = GapsIn(passed, TimeSpan.FromMinutes(1));
        var away = Sum(GapReason.Away);
        var worked = passed.Duration - away - Sum(GapReason.NotRunning);
        var programs = new (string Path, double Running, double Active)[]
        {
            (@"C:\Program Files\Google\Chrome\Application\chrome.exe", 0.95, 0.38),
            (@"D:\Games\Example\game.exe", 0.22, 0.2),
            (@"C:\Apps\Telegram.exe", 1, 0.09),
            (@"C:\Program Files\Python\python.exe", 0.3, 0.02),
            (@"C:\Windows\explorer.exe", 1, 0.0004),
            (@"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe", 1, 0),
            (@"C:\Windows\System32\SearchIndexer.exe", 1, 0),
        };
        return new UsageReport(
            [
                .. programs.Select(program => new UsageRow(
                    new UsageProgram(program.Path.ToUpperInvariant(), Path.GetFileName(program.Path), program.Path),
                    worked * program.Running,
                    worked * (program.Active * FocusShare),
                    program.Active > 0)),
            ],
            Omitted: 0,
            worked,
            worked * FocusShare,
            away);

        TimeSpan Sum(GapReason reason) =>
            gaps.Where(gap => gap.Reason == reason).Aggregate(TimeSpan.Zero, (sum, gap) => sum + gap.Range.Duration);
    }

    private static ProcessHistory History(ProcessKey key, TimeRange range)
    {
        var step = range.Duration.TotalHours <= 2 ? TimeSpan.FromSeconds(5)
            : range.Duration.TotalHours <= 33 ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(1);
        var gaps = GapsIn(range, step);
        var points = new List<HistoryPoint>();
        for (var time = new DateTime(range.FromUtc.Ticks / step.Ticks * step.Ticks, DateTimeKind.Utc); time < range.ToUtc; time += step)
        {
            if (!gaps.Any(gap => time >= gap.Range.FromUtc && time < gap.Range.ToUtc) && Point(key, time, step) is { } point)
                points.Add(point);
        }

        return new ProcessHistory(step, points, gaps);
    }

    private static HistoryPoint? Point(ProcessKey key, DateTime time, TimeSpan step)
    {
        var hour = time.TimeOfDay.TotalHours;
        var noise = (((time.Ticks / step.Ticks * 7919) + key.Pid) % 100) / 100.0;
        var (cpu, megabytes, io) = key.Pid switch
        {
            8844 => (4 + (6 * Math.Abs(Math.Sin(hour * 2))) + (5 * noise), 1800 + (900 * Math.Sin(hour / 3)), 0.4),
            15320 when hour is >= 13.2 and < 15.6 => (38 + (14 * noise), 3100 + (500 * (hour - 13.2)), 6.0),
            15320 => (0, 0, 0),
            4120 when hour is >= 11 and < 11.4 => (22 + (10 * noise), 420, 40.0),
            4120 => (0.4 * noise, 260, 0.1),
            _ => (1.5 * noise, 60 + (key.Pid / 50.0), 0.02),
        };

        // Тихий процесс служба не пишет совсем
        if (megabytes == 0 || (cpu < 0.2 && time.Minute % 5 != 0))
            return null;

        var bytes = (long)(megabytes * 1048576);
        var moved = (long)(io * noise * 1048576 * step.TotalSeconds);
        return new HistoryPoint(time, cpu, Math.Min(100, cpu * (1.3 + noise)), bytes, bytes * 7 / 10, moved, moved / 3);
    }

    private static List<HistoryGap> GapsIn(TimeRange range, TimeSpan step)
    {
        var gaps = new List<HistoryGap>();
        for (var day = range.FromUtc.Date.AddDays(-1); day < range.ToUtc; day = day.AddDays(1))
        {
            Add(day.AddHours(21), TimeSpan.FromHours(8), GapReason.Away);
            Add(day.AddHours(9.5), TimeSpan.FromMinutes(25), GapReason.NotRunning);
        }

        return gaps;

        void Add(DateTime from, TimeSpan duration, GapReason reason)
        {
            var start = from < range.FromUtc ? range.FromUtc : from;
            var end = from + duration > range.ToUtc ? range.ToUtc : from + duration;
            if (end - start >= step)
                gaps.Add(new HistoryGap(new TimeRange(start, end), reason));
        }
    }

    private static IEnumerable<MemoryEvent> Shortages(TimeRange range)
    {
        const long gigabyte = 1L << 30;
        for (var day = range.ToUtc.Date; day >= range.FromUtc.Date; day = day.AddDays(-1))
        {
            var time = day.AddHours(15.4);
            if (time >= range.FromUtc && time < range.ToUtc)
                yield return new MemoryEvent(time, gigabyte / 3, 23 * gigabyte, 24 * gigabyte, [new MemoryEventCulprit("game.exe", 4 * gigabyte)]);
        }
    }
}
