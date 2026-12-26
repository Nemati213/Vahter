using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vahter.Native;
using Vahter.Native.Pipes;
using Vahter.Service.Recording;

namespace Vahter.Service;

/// <summary>Настоящая служба: настоящие процессы, часы и канал.</summary>
internal sealed class Worker(ServiceSettings settings, ILogger<Worker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Windows ждёт, что служба ответит «запущена» быстро, а первое чтение журнала сна занимает почти секунду
        await Task.Yield();
        try
        {
            using var windows = WindowsSources.Open(TimeProvider.System);
            var context = ProtectionContexts.Create() with { VahterDirectory = AppContext.BaseDirectory };
            var server = new PipeServer(settings.UserSid, TimeProvider.System);
            server.Failed += log.RequestFailed;
            await ServiceCore.RunAsync(settings, windows, context, server, TimeProvider.System, log, stoppingToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        {
            log.Crashed(error);

            // Обычная остановка для Windows значит «так и надо». Перезапустит она только ту службу, которая вышла с ошибкой
            Environment.Exit(1);
        }
    }
}
