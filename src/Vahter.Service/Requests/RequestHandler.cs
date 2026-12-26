using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Service.Recording;

namespace Vahter.Service.Requests;

/// <summary>Отвечает приложению. Кто спрашивает и сколько раз в секунду, уже проверил канал.</summary>
internal sealed class RequestHandler(
    IHistoryReader history, HistoryRecorder recorder, ProcessActions actions, bool actionsEnabled, TimeProvider time)
    : IServiceRequestHandler
{
    private readonly DateTime _startedAt = time.GetUtcNow().UtcDateTime;

    public async Task<ServiceResponse> HandleAsync(
        ServiceRequest request, ServiceCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        // Сбой диска внутри действия сюда не доходит: журнал и список замороженных ошибок не бросают
        if (request is ProcessActionRequest action)
            return actions.Run(action, caller);

        try
        {
            return request switch
            {
                GetStatusRequest x => new StatusResponse(x.Id, Status()),
                GetTopConsumersRequest x => new TopConsumersResponse(
                    x.Id, await history.GetTopAsync(x.Range, x.By, x.Limit, cancellationToken).ConfigureAwait(false)),
                GetProcessHistoryRequest x => new ProcessHistoryResponse(
                    x.Id,
                    await history.GetProcessAsync(x.Key, x.Range, IpcProtocol.MaxHistoryPoints, cancellationToken).ConfigureAwait(false)),
                GetActionsRequest x => new ActionsResponse(
                    x.Id, await history.GetActionsAsync(x.Range, x.Limit, cancellationToken).ConfigureAwait(false)),
                GetMemoryEventsRequest x => new MemoryEventsResponse(
                    x.Id, await history.GetMemoryEventsAsync(x.Range, x.Limit, cancellationToken).ConfigureAwait(false)),
                GetUsageRequest x when recorder.Usage is { } usage => new UsageResponse(
                    x.Id, await usage.ReadAsync(x.Range, IpcProtocol.MaxRows, cancellationToken).ConfigureAwait(false)),
                ReportFocusRequest x when recorder.Usage is { } usage => new FocusResponse(
                    x.Id, usage.AddFocus(x.Intervals, caller.SessionId, time.GetUtcNow().UtcDateTime)),
                GetUsageRequest or ReportFocusRequest => new ErrorResponse(request.Id, ServiceError.HistoryUnavailable),
                _ => new ErrorResponse(request.Id, ServiceError.BadRequest),
            };
        }
        catch (IOException)
        {
            return new ErrorResponse(request.Id, ServiceError.HistoryUnavailable);
        }
    }

    private ServiceStatus Status() => new(
        _startedAt, recorder.Origin, recorder.LostEvents, actionsEnabled, history.State, history.SizeBytes);
}
