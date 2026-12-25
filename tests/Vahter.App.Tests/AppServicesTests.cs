using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.ViewModels;

namespace Vahter.App.Tests;

public sealed class AppServicesTests
{
    [Fact]
    public async Task Every_registered_service_can_be_built()
    {
        // Build сам проверяет все регистрации и бросает исключение, если зависимости не хватает
        await using var services = AppServices.Build(new FakePlatform().Register);

        Assert.NotNull(services.GetRequiredService<MainWindowViewModel>());
    }

    [Fact]
    public async Task Real_registration_builds_every_service()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"vahter-test-{Guid.NewGuid():N}");
        try
        {
            IServiceCollection? registered = null;
            await using var services = AppServices.Build(collection =>
            {
                registered = collection;
                PlatformServices.Register(collection, folder);
            });

            // Окну нужен поток интерфейса, его собирает MainWindowTests
            foreach (var type in registered!.Select(service => service.ServiceType).Where(type => type != typeof(MainWindow)))
                Assert.NotNull(services.GetRequiredService(type));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}
