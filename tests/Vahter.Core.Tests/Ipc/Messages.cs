using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;

namespace Vahter.Core.Tests.Ipc;

/// <summary>По одному правильному сообщению каждого вида.</summary>
internal static class Messages
{
    public static readonly DateTime Start = new DateTime(2026, 12, 21, 2, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);

    public static readonly ProcessKey Key = new(int.MaxValue, Start.ToFileTimeUtc());

    public static readonly TimeRange Week = new(Start, Start.AddDays(7));

    // Самый длинный обычный путь, и весь кириллицей
    public static readonly string LongPath = @"C:\" + new string('Ж', 257);

    public static readonly IReadOnlyList<ServiceRequest> Requests =
    [
        new HelloRequest(1, IpcProtocol.Version),
        new GetStatusRequest(2),
        new GetTopConsumersRequest(3, Week, LoadKind.Memory, 50),
        new GetProcessHistoryRequest(4, Key, Week),
        new GetActionsRequest(5, Week, 50),
        new GetMemoryEventsRequest(6, Week, 50),
        new GetUsageRequest(7, Week),
        new ReportFocusRequest(8, [Focus(0, Key), Focus(1, null)]),
        new KillRequest(9, Key, Confirmed: true),
        new KillTreeRequest(10, Key, Confirmed: false),
        new SuspendRequest(11, Key, Confirmed: true),
        new ResumeRequest(12, Key),
        new SetPriorityRequest(13, Key, ProcessPriority.BelowNormal, Confirmed: false),
        new SetAffinityRequest(14, Key, ulong.MaxValue, Confirmed: false),
    ];

    public static readonly IReadOnlyList<ServiceResponse> Responses =
    [
        new ErrorResponse(0, ServiceError.BadRequest),
        new HelloResponse(1, IpcProtocol.Version),
        new StatusResponse(2, new ServiceStatus(Start, ProcessEventOrigin.Etw, 3, true, HistoryState.Ready, 1 << 20)),
        new TopConsumersResponse(3, new TopConsumers([Consumer()], [Gap()])),
        new ProcessHistoryResponse(4, new ProcessHistory(TimeSpan.FromMinutes(1), [Point(0)], [Gap()])),
        new ActionsResponse(5, [Entry()]),
        new MemoryEventsResponse(6, [new MemoryEvent(Start, 1, 2, 3, [new MemoryEventCulprit("Игра.exe", 4)])]),
        new UsageResponse(7, Report(1)),
        new FocusResponse(8, 2),
        new ActionResponse(9, ActionResult.Refused(RefusalReason.Critical)),
        new TreeResponse(10, new TreeResult(ActionResult.Done, [new TreeResultItem(Key, "a.exe", ActionResult.Failed(5))])),
    ];

    public static FocusInterval Focus(int index, ProcessKey? key) =>
        new(Start.AddSeconds(index), Start.AddSeconds(index + 1), key);

    public static JournalEntry Entry() => new()
    {
        AtUtc = Start,
        Action = ProcessAction.SetAffinity,
        Target = Key,
        TargetName = "Программа.exe",
        TargetPath = LongPath,
        Initiator = ActionInitiator.Rule("Ночью тише"),
        Result = ActionResult.NeedsConfirmation(RefusalReason.Impostor),
        Argument = "0xFFFFFFFFFFFFFFFF",
    };

    public static ConsumerRow Consumer() => new(
        Key, "Программа.exe", LongPath, new TimeSpan(1, 2, 3, 4, 5), long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue);

    public static HistoryPoint Point(int index) =>
        new(Start.AddMinutes(index), 100 / 3.0, 200 / 3.0, long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue);

    public static UsageReport Report(int rows) => new(
        [.. Enumerable.Range(0, rows).Select(_ => new UsageRow(
            new UsageProgram(LongPath, "Программа.exe", LongPath), TimeSpan.FromHours(30), TimeSpan.FromTicks(1_234_567), true))],
        Omitted: 5,
        RunKnown: TimeSpan.FromHours(100),
        FocusKnown: TimeSpan.Zero,
        Away: TimeSpan.FromHours(68));

    private static HistoryGap Gap() => new(new TimeRange(Start, Start.AddHours(1)), GapReason.EventsLost);
}
