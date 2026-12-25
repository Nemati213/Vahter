using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using WindowsTheme = Wpf.Ui.Appearance.SystemTheme;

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

    [Fact]
    public async Task Capture_failure_is_told_once_beside_the_action_result_and_closes_itself()
    {
        await using var services = Build(out var model);
        Show();
        Assert.True(SpinWait.SpinUntil(() => model.Processes.Count == 1, TimeSpan.FromSeconds(20)));
        var spoken = 0;
        model.CaptureProblem.Announced += _ => spoken++;
        services.GetRequiredService<Notice>().Show(InfoBarSeverity.Success, "Закрыт a.exe");

        _platform.Fail();
        Assert.True(model.CaptureProblem.IsOpen);
        model.CaptureProblem.IsOpen = false;
        _platform.Fail();
        Assert.False(model.CaptureProblem.IsOpen);
        Assert.Equal(1, spoken);
        Assert.Equal("Закрыт a.exe", services.GetRequiredService<Notice>().Message);

        model.CaptureProblem.IsOpen = true;
        Show();
        Assert.True(SpinWait.SpinUntil(() => !model.CaptureProblem.IsOpen, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task Memory_is_watched_while_the_window_is_minimized()
    {
        await using var services = Build(out var model);
        var signals = new List<bool>();
        model.Memory.CriticalChanged += signals.Add;
        model.SetActive(false);

        Show(new MemoryPressure(PressureLevel.Critical, PressureLevel.Normal, []));
        Show(new MemoryPressure(PressureLevel.Critical, PressureLevel.Normal, []));
        Assert.True(model.Memory.Warning.IsOpen);
        Assert.Equal([true], signals);

        Show();
        Assert.Equal([true, false], signals);
    }

    [Theory]
    [InlineData(true, true, WindowsTheme.HC1, ApplicationTheme.HighContrast)]
    [InlineData(false, true, WindowsTheme.HC1, ApplicationTheme.Light)]
    [InlineData(false, false, WindowsTheme.HC1, ApplicationTheme.Dark)]
    public void Theme_changes_only_when_windows_really_changed_it(bool contrast, bool light, WindowsTheme windows, ApplicationTheme expected)
    {
        var look = Shell.SystemTheme.Choose(contrast, light, windows);

        Assert.Equal(expected, look.Theme);
        Assert.Equal(look, Shell.SystemTheme.Choose(contrast, light, windows));
        Assert.Equal(contrast, look != Shell.SystemTheme.Choose(contrast, light, WindowsTheme.HC2));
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

    private void Show(MemoryPressure? pressure = null) => _platform.Show(new MonitorFrame(
        DateTime.UtcNow, Tree.Of((10, 0, "alive.exe", 10)), [], new MemoryStatus(100, 50, 50, 100), pressure ?? MemoryPressure.None));

    private sealed class ImmediateUi : IUiThread
    {
        public void Post(Action action) => action();
    }
}
