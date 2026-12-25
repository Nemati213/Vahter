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
}
