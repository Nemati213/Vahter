using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Focus;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.Desktop;

namespace Vahter.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // До служб: второй экземпляр не должен открыть журнал и список замороженных
        var isFromWindows = e.Args.Contains(IAutostart.TrayOption);
        var start = SingleInstance.TryStart("Vahter.App", TimeSpan.FromSeconds(6), out _instance, isQuiet: isFromWindows);
        if (_instance is null)
        {
            if (start == StartOutcome.Unreachable && !isFromWindows)
                MessageBox.Show(Strings.AlreadyRunning, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // До первого окна. Видеодрайвер держит на каждое приложение сотню с лишним мегабайт,
        // а списку, который меняется раз в секунду, видеокарта не нужна
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        _services = AppServices.Build(PlatformServices.Register);
        SystemTheme.Apply();
        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        if (isFromWindows)
            window.StartHidden();
        else
            window.Show();
        _services.GetRequiredService<FocusReporter>().Start();
        _instance.OnShowRequested(() => Dispatcher.BeginInvoke(window.BringToFront));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.StopListening();

        // Здесь, а не вместе со службами: окно значка может закрыть только поток, который его создал
        _services?.GetRequiredService<ITrayIcon>().Dispose();

        // Не в потоке интерфейса: остановка монитора может ждать свой последний кадр
        if (_services is { } services)
            Task.Run(async () => await services.DisposeAsync()).Wait(TimeSpan.FromSeconds(5));
        _instance?.Dispose();
        base.OnExit(e);
    }
}
