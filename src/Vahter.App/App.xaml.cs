using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Shell;

namespace Vahter.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // До первого окна. Видеодрайвер держит на каждое приложение сотню с лишним мегабайт,
        // а списку, который меняется раз в секунду, видеокарта не нужна
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        _services = AppServices.Build(PlatformServices.Register);
        SystemTheme.Apply();
        MainWindow = _services.GetRequiredService<MainWindow>();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Не в потоке интерфейса: остановка монитора может ждать свой последний кадр
        if (_services is { } services)
            Task.Run(async () => await services.DisposeAsync()).Wait(TimeSpan.FromSeconds(5));
        base.OnExit(e);
    }
}
