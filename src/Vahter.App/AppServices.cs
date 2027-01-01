using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Lists;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Rules;

namespace Vahter.App;

/// <summary>Единственное место, где собираются зависимости приложения.</summary>
internal static class AppServices
{
    /// <param name="registerPlatform">Регистрирует интерфейсы из Core и текст причины отказа.</param>
    public static ServiceProvider Build(Action<IServiceCollection> registerPlatform)
    {
        var services = new ServiceCollection();
        registerPlatform(services);

        services.AddSingleton<IUiThread, DispatcherUiThread>();
        services.AddSingleton<IconLoader>();
        services.AddSingleton<IIconLoader>(provider => provider.GetRequiredService<IconLoader>());
        services.AddSingleton<ContentDialogs>();
        services.AddSingleton<IDialogs>(provider => provider.GetRequiredService<ContentDialogs>());
        services.AddSingleton<Notice>();
        services.AddSingleton<ProcessActions>();
        services.AddSingleton<ExitGuard>();
        services.AddSingleton<TrayPresence>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<UsageViewModel>();
        services.AddSingleton<RuleWatcher>();
        services.AddSingleton<BackgroundWatcher>();
        services.AddSingleton<ICloseWarningView, CloseWarningView>();
        services.AddSingleton<RuleAlerts>();
        services.AddSingleton<RulesViewModel>();
        services.AddSingleton<StartupViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        // Забытая регистрация должна всплыть при запуске, а не при открытии нужного экрана
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
