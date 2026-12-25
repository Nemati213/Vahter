using Vahter.Core.History;
using Vahter.Core.Processes;

namespace Vahter.Core.Ipc;

/// <summary>
/// Что в запросе видно без состояния службы и без часов. Остальное (возраст отрезков, знаком ли процесс,
/// политика) служба проверяет сама.
/// </summary>
internal static class RequestRules
{
    private static readonly long MaxCreateTime = DateTime.MaxValue.ToFileTimeUtc();

    public static bool IsValid(ServiceRequest request) => request.Id > 0 && request switch
    {
        HelloRequest or GetStatusRequest => true,
        GetTopConsumersRequest x => IsHistory(x.Range) && IsRowCount(x.Limit) && Enum.IsDefined(x.By),
        GetProcessHistoryRequest x => IsProcess(x.Key) && IsHistory(x.Range),
        GetActionsRequest x => IsHistory(x.Range) && IsRowCount(x.Limit),
        GetMemoryEventsRequest x => IsHistory(x.Range) && IsRowCount(x.Limit),
        GetUsageRequest x => x.Range.IsValid && x.Range.Duration <= IpcProtocol.MaxUsageRange,
        ReportFocusRequest x => AreIntervals(x.Intervals),
        KillRequest or KillTreeRequest or SuspendRequest or ResumeRequest => IsProcess(((ProcessActionRequest)request).Key),
        SetPriorityRequest x => IsProcess(x.Key) && Enum.IsDefined(x.Priority),
        SetAffinityRequest x => IsProcess(x.Key) && x.Mask != 0,

        // Новая команда не пройдёт, пока для неё здесь нет строки
        _ => false,
    };

    private static bool IsHistory(TimeRange range) => range.IsValid && range.Duration <= IpcProtocol.MaxHistoryRange;

    private static bool IsRowCount(int limit) => limit is > 0 and <= IpcProtocol.MaxRows;

    // Время за верхней границей уронило бы ProcessKey.StartedAtUtc
    private static bool IsProcess(ProcessKey key) => key.Pid > 0 && key.CreateTime > 0 && key.CreateTime <= MaxCreateTime;

    private static bool AreIntervals(IReadOnlyList<FocusInterval> intervals)
    {
        if (intervals.Count is 0 or > IpcProtocol.MaxFocusIntervals)
            return false;

        var previousEnd = DateTime.MinValue;
        foreach (var interval in intervals)
        {
            // null в списке строгий разбор пропускает
            if (interval is null
                || !new TimeRange(interval.FromUtc, interval.ToUtc).IsValid
                || interval.FromUtc < previousEnd
                || (interval.Key is { } key && !IsProcess(key)))
            {
                return false;
            }

            previousEnd = interval.ToUtc;
        }

        return true;
    }
}
