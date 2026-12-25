using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Actions;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Window_shows_both_pages_and_real_dialogs_without_binding_errors()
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
        // Иначе продолжения команд уйдут из потока окна
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var errors = new Errors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);

        var application = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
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
            new MemoryPressure(PressureLevel.Low, PressureLevel.Critical, [new MemoryCulprit(program, 50)])));

        // Проводник раскрывается сам
        WaitFor(() => model.Processes.Count == 2);
        Assert.True(model.Memory.Warning.IsOpen);
        model.ShowCulpritCommand.Execute(null);
        WaitFor(() => model.SelectedProgram is not null);
        model.ShowInTreeCommand.Execute(null);
        WaitFor(() => model.Selected?.Key == Tree.Key(20));
        window.UpdateLayout();

        ConfirmKill(platform, window, model);
        ChooseCores(platform, window, model);
        CloseWithFrozen(platform, window);
        Assert.Empty(errors.Messages);
    }

    private static void ConfirmKill(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        platform.Paths[Tree.Key(20)] = @"C:\Apps\chrome.exe";
        platform.Plan = new TreePlan(Tree.Key(20), ProtectionVerdict.Allow, []);
        model.KillTreeCommand.Execute(null);
        Press(WaitForDialog(window), "CloseButton");
        WaitFor(() => window.DialogHost.Content is null);

        model.KillCommand.Execute(null);
        Press(WaitForDialog(window), "PrimaryButton");
        WaitFor(() => platform.Calls.Contains("kill 20 False"));
        WaitFor(() => window.DialogHost.Content is null);
    }

    private static void ChooseCores(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        platform.Alive[Tree.Key(20)] = new FakeProcess(Tree.Key(20))
        {
            Affinity = new AffinityInfo(0b01, 0b11),
            Priority = ProcessPriority.High,
        };
        _ = model.MarkPriorityAsync();
        WaitFor(() => model.Priorities.Any(choice => choice.IsCurrent));
        Assert.Equal(ProcessPriority.High, model.Priorities.Single(choice => choice.IsCurrent).Priority);

        model.ChooseCoresCommand.Execute(null);
        var dialog = WaitForDialog(window);
        var cores = (CoresViewModel)((CoresView)dialog.Content).DataContext;
        var apply = (UIElement)dialog.Template.FindName("PrimaryButton", dialog);
        cores.Cores[0].IsSelected = false;
        Assert.True(apply.IsVisible);
        Assert.False(apply.IsEnabled);

        cores.Cores[1].IsSelected = true;
        Press(dialog, "PrimaryButton");
        WaitFor(() => platform.Calls.Contains("cores 20 2 False"));
        WaitFor(() => window.DialogHost.Content is null);
    }

    private static void CloseWithFrozen(FakePlatform platform, MainWindow window)
    {
        platform.Freeze((20, "chrome.exe"));
        var isClosed = false;
        window.Closed += (_, _) => isClosed = true;

        window.Close();
        var dialog = WaitForDialog(window);
        window.Close();
        Settle();
        Assert.Same(dialog, window.DialogHost.Content);

        Press(dialog, "CloseButton");
        WaitFor(() => window.DialogHost.Content is null);
        Settle();
        Assert.False(isClosed);

        window.Close();
        Press(WaitForDialog(window), "PrimaryButton");
        WaitFor(() => isClosed);
        Assert.Contains("resume 20", platform.Calls);
    }

    private static ContentDialog WaitForDialog(MainWindow window)
    {
        WaitFor(() => window.DialogHost.Content is ContentDialog { IsLoaded: true });
        Settle();
        return (ContentDialog)window.DialogHost.Content;
    }

    private static void Press(ContentDialog dialog, string button) =>
        ((IInvokeProvider)new ButtonAutomationPeer((System.Windows.Controls.Button)dialog.Template.FindName(button, dialog))).Invoke();

    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void WaitFor(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Окно не дождалось данных");
            Settle();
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
