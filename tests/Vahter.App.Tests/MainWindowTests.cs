using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Vahter.App.Lists;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.Actions;
using Vahter.Core.Desktop;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Memory;
using Vahter.Core.Monitoring;
using Vahter.Core.Programs;
using Vahter.Core.Protection;
using Vahter.Core.Rules;
using Vahter.Core.Startup;
using Vahter.Tests.Shared;
using Wpf.Ui.Controls;

namespace Vahter.App.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Window_shows_both_pages_and_real_dialogs_without_binding_errors()
    {
        Exception? error = null;
        using var desktop = new HiddenDesktop();
        var thread = new Thread(() => error = Record.Exception(() =>
        {
            desktop.Enter();
            ShowWindow();
        }));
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

        var application = CreateWithoutStartup();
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

        platform.Paths[Tree.Key(20)] = @"C:\Apps\chrome.exe";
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

        CheckNamesAndWidths(window);
        FreezeTheRest(platform, window, model, program);
        platform.Show(new MonitorFrame(DateTime.UtcNow, tree, [program], new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
        WaitFor(() => model.Selected?.Key == Tree.Key(20) && model.Processes.Count == 2);
        CheckScrollCorner(window.ProcessList);
        CheckScrollCorner(window.ProgramList);
        ShowHistory(platform, window, model);
        ShowStartup(platform, window, model);
        FollowTheRow(platform, window, model);
        RestWhileHidden(platform, window, model);
        platform.Show(new MonitorFrame(DateTime.UtcNow, tree, [program], new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
        WaitFor(() => model.Processes.Count == 2);
        model.Selected = model.Processes.First(row => row.Key == Tree.Key(20));

        TurnEco(platform, window, model);
        model.PageIndex = 0;
        WaitFor(() => window.ProcessList.IsVisible && model.Processes.Count == 2);
        model.Selected = model.Processes.First(row => row.Key == Tree.Key(20));

        ConfirmKill(platform, window, model);
        ChooseCores(platform, window, model);
        WarnBeforeClosing(window, (CloseWarningView)services.GetRequiredService<ICloseWarningView>());
        LiveInTheTray(platform, window, model);
        CloseWithFrozen(platform, window);
        Assert.Empty(errors.Messages);
    }

    /// <summary>
    /// WPF сама ставит App.OnStartup в очередь. Здесь он открыл бы второе, настоящее окно, а при запущенном Vahter
    /// уступил бы ему и выключил приложение посреди теста.
    /// </summary>
    private static App CreateWithoutStartup()
    {
        var posted = new List<DispatcherOperation>();
        void Remember(object? sender, DispatcherHookEventArgs e) => posted.Add(e.Operation);

        var hooks = Dispatcher.CurrentDispatcher.Hooks;
        hooks.OperationPosted += Remember;
        var application = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        hooks.OperationPosted -= Remember;
        Assert.True(Assert.Single(posted).Abort());
        return application;
    }

    private static void CheckNamesAndWidths(MainWindow window)
    {
        Assert.False(window.DialogHost.Focusable);
        var names = Descendants(window).OfType<TitleBarButton>().Select(AutomationProperties.GetName).ToList();
        Assert.Superset(new HashSet<string> { "Свернуть", "Развернуть", "Закрыть" }, names.ToHashSet());
        Assert.All(Descendants(window).OfType<InfoBar>(), bar => Assert.Equal("Закрыть сообщение",
            AutomationProperties.GetName((DependencyObject)bar.Template.FindName("CloseButton", bar))));

        // Поле ниже обычного, и со своими отступами WPF-UI срезало бы буквам низ
        var search = window.SearchBox;
        Assert.True(search.ExtentHeight > 0 && search.ViewportHeight >= search.ExtentHeight - 0.5,
            $"Поиск: строке нужно {search.ExtentHeight}, а места {search.ViewportHeight}");

        foreach (var width in new[] { 720.0, 1059, 1060, 1200 })
        {
            window.Width = width;
            Settle();
            window.UpdateLayout();
            var title = window.TitleText;
            var natural = new System.Windows.Controls.TextBlock { Text = title.Text, FontSize = title.FontSize, FontWeight = title.FontWeight, FontFamily = title.FontFamily };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(title.ActualWidth >= natural.DesiredSize.Width - 1, $"{width}: заголовок обрезан");
            Assert.True(window.Toolbar.ActualHeight < 48, $"{width}: кнопки в два ряда");
        }
    }

    /// <summary>У частично замороженного на одну кнопку больше, и она помещается рядом с остальными.</summary>
    private static void FreezeTheRest(FakePlatform platform, MainWindow window, MainWindowViewModel model, ProgramSummary program)
    {
        Assert.False(window.SuspendRestButton.IsVisible);
        platform.FrozenAtUtc = DateTime.UnixEpoch;
        platform.Freeze((20, "chrome.exe"));
        platform.Show(new MonitorFrame(DateTime.UtcNow, Tree.Of(Tree.Frozen(20, "chrome.exe", suspendedThreads: 1)), [program],
            new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
        WaitFor(() => window.SuspendRestButton.IsVisible);
        CheckNamesAndWidths(window);

        var column = ((System.Windows.Controls.GridView)window.ProcessList.View).Columns[6];
        foreach (var text in new[] { Strings.StateFrozenPartly, Strings.StateResumedOutside })
        {
            var natural = new System.Windows.Controls.TextBlock { Text = text, FontSize = 14, FontFamily = window.FontFamily };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(natural.DesiredSize.Width + 12 <= column.Width, $"{text}: {natural.DesiredSize.Width} в {column.Width}");
        }

        ((IInvokeProvider)new ButtonAutomationPeer(window.SuspendRestButton)).Invoke();
        WaitFor(() => platform.Calls.Contains("suspend 20 False"));
        platform.Frozen.Clear();
        platform.Alive.Clear();
        platform.FrozenAtUtc = DateTime.MaxValue;
    }

    /// <summary>Флажок виден только у программ, помещается рядом с кнопками и показывает то, что вышло.</summary>
    private static void TurnEco(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        Assert.False(window.EcoBox.IsVisible);
        model.PageIndex = 1;
        WaitFor(() => window.EcoBox.IsVisible && model.Programs.Count == 1);
        model.SelectedProgram = null;
        Assert.False(window.EcoBox.IsEnabled);
        model.SelectedProgram = model.Programs[0];
        Assert.True(window.EcoBox.IsEnabled);
        CheckNamesAndWidths(window);

        window.EcoBox.IsChecked = true;
        WaitFor(() => model.Programs[0].IsEco);
        Settle();
        Assert.True(window.EcoBox.IsChecked);
        Assert.Contains("speed 20 Eco", platform.Calls);
        window.EcoBox.IsChecked = false;
        WaitFor(() => !model.Programs[0].IsEco);
        Assert.Contains("speed 20 Auto", platform.Calls);

        // Пока Windows думает, флажок стоит там, куда его поставил человек, а после отказа возвращается
        platform.SpeedAnswers[Tree.Key(20)] = ActionResult.Refused(RefusalReason.Critical);
        window.EcoBox.IsChecked = true;
        Assert.True(window.EcoBox.IsChecked);
        WaitFor(() => window.EcoBox.IsChecked == false);
        Assert.Empty(platform.Rules.Rules.EcoPrograms);
        platform.SpeedAnswers.Clear();
    }

    private static void ShowHistory(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        var history = model.History;
        var chart = window.HistoryPage.Chart;
        var list = window.HistoryPage.List;
        platform.Service.Error = ServiceError.Unavailable;
        model.PageIndex = 2;
        WaitFor(() => history.Problem == Strings.ServiceUnavailable);
        window.UpdateLayout();
        Assert.False(chart.IsVisible);
        Assert.False(window.ProcessList.IsVisible);
        Assert.False(model.KillCommand.CanExecute(null));

        platform.Service.Error = null;
        history.PeriodIndex = 1;
        WaitFor(() => history.Chart is not null);

        // В самом маленьком окне график и список живы: страница прокручивается
        foreach (var (width, height) in new[] { (720.0, 480.0), (1200, 760) })
        {
            (window.Width, window.Height) = (width, height);
            Settle();
            window.UpdateLayout();
            Assert.True(chart.ActualHeight >= 96 && list.ActualHeight >= 90, $"{width}: график {chart.ActualHeight}, список {list.ActualHeight}");
        }

        // С клавиатуры видно то же, что под мышью, а Enter приближает
        chart.Focus();
        Press(window, Key.Home);
        Assert.Equal(history.Chart!.Range.FromUtc, history.Moment);
        Press(window, Key.Right);
        Assert.Equal(history.Chart.Range.FromUtc + (history.Chart.Range.Duration / 100), history.Moment);
        Assert.Equal(history.Readout, UIElementAutomationPeer.CreatePeerForElement(chart).GetHelpText());
        Press(window, Key.Enter);
        WaitFor(() => history.Chart.Range.Duration == TimeSpan.FromHours(1));
        Press(window, Key.Escape);
        Assert.Null(history.Moment);

        ShowUsage(window, model);
        ShowRules(platform, window, model);
        model.PageIndex = 0;
        WaitFor(() => window.ProcessList.IsVisible);
        model.Selected = model.Processes.First(row => row.Key == Tree.Key(20));
        Settle();
    }

    /// <summary>Скрытая страница не рисуется и памяти на это не тратит, но возвращается такой, какой была.</summary>
    private static void RestWhileHidden(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        var list = window.ProcessList;
        model.PageIndex = 0;
        ShowMany(90);
        WaitFor(() => model.Processes.Count == 90);
        model.Selected = model.Processes[45];
        list.ScrollIntoView(model.Processes[45]);
        Settle();
        var scroll = Descendants(list).OfType<System.Windows.Controls.ScrollViewer>().First();
        var offset = scroll.VerticalOffset;
        Assert.True(offset > 0);
        Assert.Null(VisualTreeHelper.GetParent(window.HistoryPage));
        Assert.Null(VisualTreeHelper.GetParent(window.ProgramList));

        model.PageIndex = 2;
        Settle();
        Assert.NotNull(VisualTreeHelper.GetParent(window.HistoryPage));
        Assert.Null(VisualTreeHelper.GetParent(list));

        // Пока страницы нет на экране, приходят и новые процессы, и новая тема
        list.SetResourceReference(FrameworkElement.TagProperty, "Проба");
        window.Resources["Проба"] = "новая тема";
        ShowMany(91);
        Settle();
        model.PageIndex = 0;
        WaitFor(() => model.Processes.Count == 91);
        Settle();
        Assert.Equal("новая тема", list.Tag);
        Assert.Equal(91, list.Items.Count);
        Assert.Equal(offset, scroll.VerticalOffset);
        Assert.Same(model.Processes[45], list.SelectedItem);
        Assert.True(((FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(45)).IsVisible);

        void ShowMany(int count) => platform.Show(new MonitorFrame(
            DateTime.UtcNow, Tree.Of(Enumerable.Range(100, count).Select(pid => (pid, 0, $"p{pid}.exe", 1000 - pid)).ToArray()), [],
            new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
    }

    private static void ShowStartup(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        platform.Startup.Entries = [.. Enumerable.Range(0, 40).Select(i => new StartupEntry
        {
            Place = (StartupPlace)(i % Enum.GetValues<StartupPlace>().Length),
            RawName = $"raw{i}",
            Location = "here",
            Name = $"Программа {i}",
            IsOn = i % 2 == 0,
            IsFileMissing = i == 4,
            ProgramKeys = [$"K{i}"],
        })];
        model.PageIndex = 5;
        WaitFor(() => model.Startup.Rows.Count == 40);
        Assert.Equal("Автозагрузка", window.TitleText.Text);
        Assert.False(window.ProcessList.IsVisible);
        var list = window.StartupPage.List;
        foreach (var (width, height) in new[] { (720.0, 480.0), (1200, 760) })
        {
            (window.Width, window.Height) = (width, height);
            Settle();
            window.UpdateLayout();
            Assert.True(list.IsVisible && list.ActualHeight >= 90, $"{width}: список {list.ActualHeight}");
        }

        // Состояние и место видны целиком: ради них страницу и открывают
        var columns = ((System.Windows.Controls.GridView)list.View).Columns;
        var texts = Enum.GetValues<StartupPlace>().Select(place => (4, Lists.StartupRow.NameOf(place), 16))
            .Concat([(1, Strings.StartupOn, 0), (1, Strings.StartupOff, 0), (1, Strings.StartupOnce, 0), (3, Strings.StartupNotRunning, 0)]);
        foreach (var (column, text, margin) in texts)
        {
            var natural = new System.Windows.Controls.TextBlock { Text = text, FontSize = 12, FontFamily = window.FontFamily };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(natural.DesiredSize.Width + margin + 12 <= columns[column].Width, $"{text}: {natural.DesiredSize.Width} в {columns[column].Width}");
        }

        foreach (var column in Enumerable.Range(0, columns.Count))
        {
            var header = (System.Windows.Controls.GridViewColumnHeader)columns[column].Header;
            var natural = new System.Windows.Controls.TextBlock { Text = (string)header.Content, FontSize = header.FontSize, FontFamily = window.FontFamily };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(natural.DesiredSize.Width + header.Padding.Left + header.Padding.Right <= columns[column].Width, $"{header.Content} не помещается");
        }

        // Страница только показывает: нажать, отметить или вписать на ней нечего
        Assert.DoesNotContain(Descendants(window.StartupPage).OfType<System.Windows.Controls.Primitives.ButtonBase>(),
            x => x is not System.Windows.Controls.GridViewColumnHeader && x.TemplatedParent is not System.Windows.Controls.Primitives.ScrollBar);
        model.PageIndex = 0;
    }

    private static void ShowUsage(MainWindow window, MainWindowViewModel model)
    {
        var list = window.UsagePage.List;
        model.PageIndex = 3;
        WaitFor(() => model.Usage.Rows.Count > 0);
        Assert.False(window.HistoryPage.IsVisible);
        Assert.False(window.ProcessList.IsVisible);
        Assert.Equal("Время работы", window.TitleText.Text);

        foreach (var (width, height) in new[] { (720.0, 480.0), (1200, 760) })
        {
            (window.Width, window.Height) = (width, height);
            Settle();
            window.UpdateLayout();
            Assert.True(list.ActualHeight >= 90, $"{width}: список {list.ActualHeight}");
        }

        // «Не меньше» в заголовке это половина смысла числа под ним: обрезать его нельзя
        var columns = ((System.Windows.Controls.GridView)list.View).Columns;
        foreach (var (column, text) in new[] { (1, Strings.ColumnActiveAtLeast), (2, Strings.ColumnRunningAtLeast) })
        {
            var header = (System.Windows.Controls.GridViewColumnHeader)columns[column].Header;
            var shown = Descendants(header).OfType<System.Windows.Controls.TextBlock>().First();
            var natural = new System.Windows.Controls.TextBlock { Text = text, FontSize = shown.FontSize, FontFamily = shown.FontFamily, FontWeight = shown.FontWeight };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(natural.DesiredSize.Width + header.Padding.Right <= columns[column].Width, $"{text}: {natural.DesiredSize.Width} в {columns[column].Width}");
        }

        // Фоновые появились, а фокус остался на своей строке
        list.UpdateLayout();
        ((UIElement)list.ItemContainerGenerator.ContainerFromIndex(1)).Focus();
        var focused = ((FrameworkElement)Keyboard.FocusedElement).DataContext;
        var before = model.Usage.Rows.Count;
        model.Usage.ShowBackground = true;
        Settle();
        Assert.True(model.Usage.Rows.Count > before);
        Assert.Same(focused, ((FrameworkElement)Keyboard.FocusedElement).DataContext);
    }

    private static void ShowRules(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        var page = window.RulesPage;
        platform.Rules.Rules = RuleSet.Default;
        for (var i = 0; i < 8; i++)
        {
            // У p0 два правила, про память и про процессор: имена у строк одинаковые, а правила разные
            var program = new UsageProgram($"P{i}", $"p{i}.exe", $@"C:\p{i}.exe");
            platform.Rules.Rules = platform.Rules.Rules.With(new LimitRule(program, 12L << 30, TimeSpan.FromHours(1), IsOn: true));
            if (i == 0)
                platform.Rules.Rules = platform.Rules.Rules.With(new CpuRule(program, 90, TimeSpan.FromHours(1), IsOn: true)).With(new BanRule(program, IsOn: true));
            platform.Rules.Write(new RuleTrigger
            {
                AtUtc = DateTime.UtcNow.AddMinutes(-i),
                ProgramName = $"p{i}.exe",
                LimitBytes = 12L << 30,
                HeldFor = TimeSpan.FromHours(1),
                PrivateBytes = 13L << 30,
                WorkingSetBytes = 1L << 30,
                Close = CloseForecast.Protected,
            });
        }

        model.PageIndex = 4;
        WaitFor(() => model.Rules.Triggers.Count == 8);
        Assert.False(window.UsagePage.IsVisible);
        Assert.Equal("Правила", window.TitleText.Text);
        Assert.Equal(10, model.Rules.Limits.Count);

        // Много своих правил не вытесняет список, и места хватает даже в самом маленьком окне
        var longest = Format.Text(Strings.RuleLimit, Format.Bytes(12L << 30), Format.Minutes(TimeSpan.FromHours(1)));
        var longestCpu = Format.Text(Strings.RuleCpuLimit, Format.Percent(90), Format.Minutes(TimeSpan.FromHours(1)));
        foreach (var (width, height, kind) in new[]
                 {
                     (720.0, 480.0, RuleKind.Memory), (720, 480, RuleKind.Cpu), (720, 480, RuleKind.Launch),
                     (1200, 760, RuleKind.Launch), (1200, 760, RuleKind.Cpu), (1200, 760, RuleKind.Memory),
                 })
        {
            (window.Width, window.Height) = (width, height);
            page.KindBox.SelectedValue = kind;
            Settle();
            window.UpdateLayout();
            Assert.Equal((kind, kind == RuleKind.Cpu, kind == RuleKind.Cpu), (model.Rules.Kind, page.ShareBox.IsVisible, page.CpuAboutText.IsVisible));
            Assert.Equal((kind == RuleKind.Launch, kind != RuleKind.Launch), (page.BanAboutText.IsVisible, page.DurationBox.IsVisible));
            Assert.True(page.List.ActualHeight >= 90, $"{width}: список {page.List.ActualHeight}");

            // В обычном окне всё, из чего складывается правило, стоит в одну строку с кнопкой
            if (width >= 1200)
                Assert.Equal(page.ProgramBox.TranslatePoint(default, page).Y, page.AddButton.TranslatePoint(default, page).Y, 4.0);

            // Имя и условие правила не сжаты соседями
            foreach (var text in Descendants(page.LimitList).OfType<System.Windows.Controls.TextBlock>().Where(x => x.Text.StartsWith("p0", StringComparison.Ordinal) || x.Text == longest || x.Text == longestCpu))
            {
                var whole = new System.Windows.Controls.TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = window.FontFamily };
                whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(text.ActualWidth >= whole.DesiredSize.Width - 1, $"{width}: «{text.Text}» {text.ActualWidth} из {whole.DesiredSize.Width}");
            }
        }

        // Самые длинные тексты видны целиком: из них складывается ответ, ради которого проба и нужна
        var columns = ((System.Windows.Controls.GridView)page.List.View).Columns;
        foreach (var (column, text, margin) in new[] { (2, longest, 0), (2, Format.Text(Strings.RuleCpuHeld, "100%", Format.Minutes(TimeSpan.FromHours(1))), 0), (3, Strings.DoneWaiting, 0), (4, Strings.CloseProtected, 0), (4, Strings.CloseFocusUnknown, 0),
                     (2, Format.Text(Strings.RuleBusy, "100%", "100%"), 0), (3, Format.Text(Strings.DoneWouldEnd, "59 мин 59 с"), 0),
                     (3, Strings.DoneNotSlowed, 0), (3, Format.Text(Strings.DoneReturned, "59 мин 59 с"), 0), (4, Strings.EndSwitchedOff, 0),
                     (4, Strings.SlowOwnPriority, 0), (4, Strings.SlowProtected, 0), (4, Strings.EndNobodyAtScreen, 0) })
        {
            var natural = new System.Windows.Controls.TextBlock { Text = text, FontSize = 12, FontFamily = window.FontFamily };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(natural.DesiredSize.Width + margin + 12 <= columns[column].Width, $"{text}: {natural.DesiredSize.Width} в {columns[column].Width}");
        }

        // Менять приоритеты разрешают отдельно, и без самого правила это разрешение ничего не значит
        Assert.Equal((false, true), (page.SlowingBox.IsChecked, page.SlowingBox.IsEnabled));
        page.SlowingBox.IsChecked = true;
        Assert.True(platform.Rules.Rules.IsSlowingOn);
        page.BackgroundBox.IsChecked = false;
        Assert.False(platform.Rules.Rules.IsBackgroundOn);
        Assert.False(page.BackgroundBox.IsChecked);
        Assert.False(page.SlowingBox.IsEnabled);
        page.BackgroundBox.IsChecked = true;
        page.SlowingBox.IsChecked = false;

        // Программу выбирают из тех, что работают сейчас. Имя и путь слышны и диктору
        var box = page.ProgramBox;
        box.IsDropDownOpen = true;
        WaitFor(() => model.Rules.Programs.Count == 1);
        box.IsDropDownOpen = false;
        box.SelectedIndex = 0;
        Assert.Contains(@"C:\Apps\chrome.exe", model.Rules.Program!.ToString(), StringComparison.Ordinal);
        Assert.True(model.Rules.AddCommand.CanExecute(null));
        // Что делает правило, видно сразу, и пока это только запись
        Assert.Equal(Strings.ReactionRecord, page.GrowthReactionBox.Text);
        var boxes = Descendants(page.LimitList).OfType<System.Windows.Controls.ComboBox>().Where(x => x.IsVisible).ToList();
        Assert.Equal(9, boxes.Count);

        // Закрывать правило про процессор не умеет, и выбрать это нельзя
        Assert.Equal((3, 2), (boxes[0].Items.Count, boxes[8].Items.Count));
        boxes[8].SelectedValue = RuleReaction.Warn;
        Assert.Equal(RuleReaction.Warn, platform.Rules.Rules.CpuLimits[0].Reaction);
        boxes[8].SelectedValue = RuleReaction.Record;
        Assert.All(boxes, x => Assert.Equal(Strings.ReactionRecord, x.Text));

        // Разрешение закрывать спрашивают, и отказ возвращает прежний выбор
        boxes[0].SelectedValue = RuleReaction.Close;
        Press(WaitForDialog(window), "CloseButton");
        WaitFor(() => window.DialogHost.Content is null);
        Settle();
        Assert.Equal(Strings.ReactionRecord, boxes[0].Text);
        boxes[0].SelectedValue = RuleReaction.Close;
        Press(WaitForDialog(window), "PrimaryButton");
        WaitFor(() => window.DialogHost.Content is null);
        Assert.Equal(RuleReaction.Close, platform.Rules.Rules.Limits[0].Reaction);
        Assert.Equal(Strings.ReactionClose, boxes[0].Text);
        platform.Rules.Rules = RuleSet.Default;
    }

    /// <summary>Окно отмены: видно целиком, фокус не забирает, любой способ его закрыть значит «не закрывать».</summary>
    private static void WarnBeforeClosing(MainWindow window, CloseWarningView view)
    {
        var said = 0;
        var warning = new CloseWarning("K", "chrome.exe", @"C:\Apps\chrome.exe", 5L << 30, 3L << 30, ["a.exe", "b.exe", "c.exe", "d.exe", "e.exe", "f.exe"]);
        var focused = Keyboard.FocusedElement;
        view.Show(warning, () => said++);
        var shown = view.Window!;
        Settle();
        shown.UpdateLayout();
        Assert.True(shown.IsVisible && shown.Topmost && !shown.IsActive);
        Assert.Same(focused, Keyboard.FocusedElement);
        Assert.Contains("chrome.exe", shown.TitleText.Text, StringComparison.Ordinal);
        Assert.Contains("3,0 ГБ", shown.MessageText.Text, StringComparison.Ordinal);
        Assert.EndsWith("e.exe…", shown.OthersText.Text, StringComparison.Ordinal);
        Assert.StartsWith("Осталось", shown.LeftText.Text, StringComparison.Ordinal);
        Assert.True(SystemParameters.WorkArea.Contains(new Rect(shown.Left, shown.Top, shown.ActualWidth, shown.ActualHeight)));

        ((IInvokeProvider)new ButtonAutomationPeer(shown.CancelButton)).Invoke();
        WaitFor(() => !shown.IsVisible);
        Assert.Equal(1, said);

        view.Show(warning, () => said++);
        view.Window!.Close();
        Assert.Equal(2, said);

        // Убрал сам Vahter: человек ничего не говорил
        view.Show(warning with { Others = [] }, () => said++);
        shown = view.Window!;
        Assert.False(shown.OthersText.IsVisible);
        view.Hide();
        Assert.False(shown.IsVisible);
        Assert.Equal(2, said);
        Assert.True(window.IsVisible);
    }

    /// <summary>В шаблоне WPF-UI на стыке полос прокрутки две белые линии. Сменится имя шаблона, и они вернутся.</summary>
    private static void CheckScrollCorner(System.Windows.Controls.ListView list)
    {
        Assert.Contains(Descendants(list), part => part is System.Windows.Controls.Primitives.ScrollBar);
        Assert.DoesNotContain(Descendants(list).OfType<System.Windows.Shapes.Rectangle>(), line => line.Fill is SolidColorBrush { Color: var color } && color == Colors.White);
    }

    /// <summary>
    /// Фокус идёт за строкой, ждёт её на списке, если она за краем, и переходит к соседней, если она исчезла.
    /// Выбор к соседней не переходит, иначе «Закрыть» целилось бы в процесс, который человек не выбирал.
    /// </summary>
    private static void FollowTheRow(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        var all = Enumerable.Range(1, 80).Select(pid => (Pid: pid, Parent: 0, Name: $"q{pid}", Megabytes: 1000 - pid)).ToList();
        void Show(params (int Pid, int Parent, string Name, int Megabytes)[] rows)
        {
            platform.Show(new MonitorFrame(DateTime.UtcNow, Tree.Of(rows), [], new MemoryStatus(100, 50, 50, 100), MemoryPressure.None));
            WaitFor(() => model.Processes.Select(row => row.Key.Pid).SequenceEqual(rows.OrderByDescending(row => row.Megabytes).Select(row => row.Pid)));
        }

        Show([.. all]);
        model.Selected = model.Processes[2];
        window.ProcessList.UpdateLayout();
        ((UIElement)window.ProcessList.ItemContainerGenerator.ContainerFromIndex(2)).Focus();
        Show([.. all.Select(row => row.Pid == 3 ? row with { Megabytes = 990 } : row)]);
        Assert.Equal(3, FocusedPid());

        var sunk = all.Select(row => row.Pid == 3 ? row with { Megabytes = 1 } : row).ToList();
        Show([.. sunk]);
        Assert.True(window.ProcessList.IsKeyboardFocusWithin);
        var source = PresentationSource.FromVisual(window)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Left) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Settle();
        Assert.Equal(3, FocusedPid());

        ReturnAndPickAnotherRow(window, model);

        // После клавиатуры WPF сам выделяет строку, на которую перешёл фокус, после мыши нет
        foreach (var lastUsed in new InputDevice[] { Mouse.PrimaryDevice, Keyboard.PrimaryDevice })
        {
            SetMostRecentInputDevice(InputManager.Current, lastUsed);
            Show([.. sunk.Where(row => row.Pid != 3)]);
            Assert.Null(model.Selected);
            Assert.Equal(80, FocusedPid());

            // Строка вернулась, например из свёрнутой ветки: выбор помнят, пока человек не выбрал другую
            Show([.. sunk]);
            Assert.Equal(3, model.Selected?.Key.Pid);
            window.ProcessList.UpdateLayout();
            ((UIElement)window.ProcessList.ItemContainerGenerator.ContainerFromItem(model.Selected!)).Focus();
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_MostRecentInputDevice")]
    private static extern void SetMostRecentInputDevice(InputManager manager, InputDevice device);

    /// <summary>Вернулся в окно и сразу выбрал другую строку, а кадр пришёл раньше отложенного возврата фокуса.</summary>
    private static void ReturnAndPickAnotherRow(MainWindow window, MainWindowViewModel model)
    {
        var focus = new RowFocus(window.ProcessList);
        focus.Leave();
        var picked = model.Processes[^2];
        ((UIElement)window.ProcessList.ItemContainerGenerator.ContainerFromItem(picked)).Focus();

        focus.BeforeChange();
        window.ProcessList.Focus();
        focus.AfterChange();
        focus.ReturnToWindow();
        Assert.Equal(picked.Key.Pid, FocusedPid());

        ((UIElement)window.ProcessList.ItemContainerGenerator.ContainerFromItem(model.Selected!)).Focus();
    }

    private static int? FocusedPid() => (Keyboard.FocusedElement as FrameworkElement)?.DataContext is ProcessRow row ? row.Key.Pid : null;

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var next in Descendants(child))
                yield return next;
        }
    }

    private static void ConfirmKill(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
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

    /// <summary>Крестик убирает окно к часам, щелчок по значку возвращает, а «Выход» закрывает, но сначала спрашивает о замороженных.</summary>
    private static void LiveInTheTray(FakePlatform platform, MainWindow window, MainWindowViewModel model)
    {
        platform.Tray.IsAvailable = true;
        platform.Tray.Vanish();
        WaitFor(() => platform.Tray.IsShown);

        // Первый раз с объяснением: передумал, потом согласился
        window.Close();
        Press(WaitForDialog(window), "CloseButton");
        WaitFor(() => window.DialogHost.Content is null);
        Settle();
        Assert.True(window.IsVisible);
        window.Close();
        Press(WaitForDialog(window), "PrimaryButton");
        WaitFor(() => !window.IsVisible);
        Assert.True(platform.Settings.IsTrayExplained);

        // У часов списки не рисуются, а о памяти говорит значок
        var tree = Tree.Of((10, 0, "explorer.exe", 10));
        void Show(PressureLevel level) => platform.Show(new MonitorFrame(
            DateTime.UtcNow, tree, [], new MemoryStatus(100, 1, 90, 100), new MemoryPressure(level, PressureLevel.Normal, [])));
        Show(PressureLevel.Normal);
        Show(PressureLevel.Critical);
        WaitFor(() => platform.Tray.Notified.Count == 1);
        Assert.Contains("Оперативка", platform.Tray.Notified[0], StringComparison.Ordinal);
        Show(PressureLevel.Normal);

        platform.Tray.Click();
        WaitFor(() => window.IsVisible);
        Settle();
        Assert.Equal(WindowState.Normal, window.WindowState);

        // Во второй раз сразу
        window.Close();
        WaitFor(() => !window.IsVisible);

        // «Выход» при спрятанном окне: вопрос виден, а отмена оставляет окно открытым
        platform.Freeze((20, "chrome.exe"));
        platform.Tray.ChooseExit();
        Press(WaitForDialog(window), "CloseButton");
        WaitFor(() => window.DialogHost.Content is null);
        Settle();
        Assert.True(window.IsVisible);
        platform.Frozen.Clear();

        // Настройки читаются при открытии страницы
        platform.Autostart.State = AutostartState.BlockedInWindows;
        model.PageIndex = 6;
        Settle();
        window.UpdateLayout();
        Assert.True(model.Settings.IsAutostart);
        Assert.Equal("Настройки", window.TitleText.Text);
        Assert.False(window.ProcessList.IsVisible);
        Assert.Empty(platform.Autostart.Asked);
        model.PageIndex = 0;

        // Дальше значка снова нет, и крестик закрывает окно, как раньше
        platform.Tray.Dispose();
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

    private static void Press(MainWindow window, Key key) => InputManager.Current.ProcessInput(
        new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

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
