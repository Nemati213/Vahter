using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Vahter.Native.Pipes;
using Vahter.Service;

var isService = WindowsServiceHelpers.IsWindowsService();
if (!isService)
    Console.OutputEncoding = Encoding.UTF8;

ServiceSettings settings;
try
{
    settings = ServiceSettings.Parse(args);
}
catch (ArgumentException error) when (!isService)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

// Без умолчаний: ни файлы настроек, ни переменные среды на службу с правами системы влиять не должны
var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
    ApplicationName = VahterService.Name,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Logging.AddFilter<EventLogLoggerProvider>(category: null, LogLevel.Warning);
builder.Logging.AddFilter<EventLogLoggerProvider>("Vahter", LogLevel.Information);
builder.Services.AddWindowsService(options => options.ServiceName = VahterService.Name);
if (!isService)
    builder.Logging.AddSimpleConsole(options => options.SingleLine = true);

builder.Services.AddSingleton(settings);
builder.Services.AddHostedService<Worker>();
await builder.Build().RunAsync();
return 0;
