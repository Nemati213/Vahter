using Vahter.Core.Ipc;
using Vahter.Core.Usage;

namespace Vahter.App.Focus;

/// <summary>
/// Раз в полминуты рассказывает службе, какое окно было активным: сама она этого не видит. Служба не отвечает:
/// отрезки ждут следующего раза.
/// </summary>
internal sealed class FocusReporter : IAsyncDisposable
{
    // При выходе из приложения ждать службу дольше нельзя: человек уже закрыл окно
    private static readonly TimeSpan LastReportTimeout = TimeSpan.FromSeconds(1);

    private readonly FocusLog _log = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly IFocusSource _source;
    private readonly IServiceClient _client;
    private readonly TimeProvider _time;
    private Task? _loop;

    public FocusReporter(IFocusSource source, IServiceClient client, TimeProvider time)
    {
        _source = source;
        _client = client;
        _time = time;
    }

    public void Start()
    {
        if (_loop is not null)
            return;

        _source.Observed += OnObserved;
        _source.Start();
        _loop = Task.Run(RunAsync);
    }

    public async ValueTask DisposeAsync()
    {
        _source.Observed -= OnObserved;
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);

            using var timeout = new CancellationTokenSource(LastReportTimeout, _time);
            await ReportAsync(timeout.Token).ConfigureAwait(false);
        }

        _stop.Dispose();
    }

    private void OnObserved(FocusSample sample) => _log.Observe(sample, _time.GetUtcNow().UtcDateTime);

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            await Task.Delay(IpcProtocol.FocusReportInterval, _time, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!_stop.IsCancellationRequested)
                await ReportAsync(_stop.Token).ConfigureAwait(false);
        }
    }

    private async Task ReportAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (_log.Pending() is { Count: > 0 } intervals)
            {
                var response = await _client.SendAsync(new ReportFocusRequest(1, intervals), cancellationToken).ConfigureAwait(false);

                // Неверный запрос не примут и во второй раз, а остальные ошибки временные
                if (response is not (FocusResponse or ErrorResponse { Error: ServiceError.BadRequest }))
                    return;

                _log.Forget(intervals[^1].ToUtc);
            }
        }
        catch (OperationCanceledException)
        {
            // Приложение закрывается или служба молчит. Непереданное станет пробелом
        }
    }
}
