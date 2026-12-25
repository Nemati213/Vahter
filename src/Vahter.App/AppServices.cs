using Microsoft.Extensions.DependencyInjection;
using Vahter.App.ViewModels;

namespace Vahter.App;

/// <summary>Единственное место, где собираются зависимости приложения.</summary>
internal static class AppServices
{
    public static ServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        // Забытая регистрация должна всплыть при запуске, а не при открытии нужного экрана
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
