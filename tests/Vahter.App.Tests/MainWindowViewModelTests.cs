using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;

namespace Vahter.App.Tests;

public sealed class MainWindowViewModelTests : IAsyncDisposable
{
    private readonly FakePlatform _platform = new();
    private readonly ManualTime _time = new();

    [Fact]
    public async Task Only_living_frozen_processes_are_offered_at_start()
    {
        _platform.Freeze((10, "alive.exe"), (99, "gone.exe"));
        await using var services = Build(out var model);
        Show();

        Assert.True(SpinWait.SpinUntil(() => model.Leftovers.IsOpen, TimeSpan.FromSeconds(20)));
        Assert.Contains("alive.exe", model.Leftovers.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("gone.exe", model.Leftovers.Message, StringComparison.Ordinal);
        Assert.Equal(10, Assert.Single(_platform.Frozen).Key.Pid);
    }

    [Fact]
    public async Task Frozen_list_is_cleaned_at_least_once_a_minute_even_when_minimized()
    {
        await using var services = Build(out var model);
        Show();
        Assert.Equal(1, _platform.Pruned);

        model.SetActive(false);
        for (var second = 0; second < 120; second += 5)
        {
            _time.Advance(5);
            Show();
        }

        // Не реже раза в минуту, но и не каждый кадр
        Assert.InRange(_platform.Pruned, 3, 6);
    }

    public ValueTask DisposeAsync() => _platform.DisposeAsync();

    private ServiceProvider Build(out MainWindowViewModel model)
    {
        var services = AppServices.Build(collection =>
        {
            _platform.Register(collection);
            collection.AddSingleton<TimeProvider>(_time);
        });
        model = ActivatorUtilities.CreateInstance<MainWindowViewModel>(services, new ImmediateUi());
        return services;
    }

    private void Show() => _platform.Show(new MonitorFrame(
        DateTime.UtcNow, Tree.Of((10, 0, "alive.exe", 10)), [], new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));

    private sealed class ImmediateUi : IUiThread
    {
        public void Post(Action action) => action();
    }
}
