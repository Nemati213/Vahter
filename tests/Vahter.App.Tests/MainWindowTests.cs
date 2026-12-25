using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.ViewModels;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;

namespace Vahter.App.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Window_shows_both_pages_without_binding_errors()
    {
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(ShowWindow));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(error);
    }

    private static void ShowWindow()
    {
        var errors = new Errors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);

        var application = new App();
        application.InitializeComponent();
        var platform = new FakePlatform();
        var services = AppServices.Build(platform.Register);
        var window = services.GetRequiredService<MainWindow>();
        var model = services.GetRequiredService<MainWindowViewModel>();
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -10000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();

        var tree = Tree.Of((10, 0, "explorer.exe", 10), (20, 10, "chrome.exe", 100));
        var program = new ProgramSummary
        {
            Id = "chrome.exe",
            ImageName = "chrome.exe",
            Roots = [Tree.Key(20)],
            ProcessCount = 1,
            Total = tree.Roots[0].Subtree,
        };
        platform.Show(new MonitorFrame(DateTime.UtcNow, tree, [program], new MemoryStatus(100, 5, 90, 100),
            new MemoryPressure(PressureLevel.Critical, MemoryShortage.Commit, [new MemoryCulprit(program, 50)])));

        // Проводник раскрывается сам
        WaitFor(() => model.Processes.Count == 2);
        Assert.True(model.Memory.Warning.IsOpen);
        model.ShowCulpritCommand.Execute(null);
        WaitFor(() => model.SelectedProgram is not null);
        model.ShowInTreeCommand.Execute(null);
        WaitFor(() => model.Selected?.Key == Tree.Key(20));
        window.UpdateLayout();
        window.Close();

        Assert.Empty(errors.Messages);
    }

    private static void WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Окно не дождалось данных");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }
    }

    private sealed class Errors : TraceListener
    {
        public List<string?> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => Messages.Add(message);
    }
}
