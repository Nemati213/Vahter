using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vahter.App.Lists;
using Vahter.App.Shell;
using Vahter.Core.Suspension;
using Vahter.Core.Tree;

namespace Vahter.App.Tests;

public sealed class IconLoaderTests
{
    private static readonly string Program = Environment.ProcessPath!;

    [Fact]
    public void Bad_file_does_not_stop_the_queue_and_all_icons_come_from_one_thread()
    {
        var ui = new QueuedUi();
        using var loader = new IconLoader(ui);
        var ready = new List<ImageSource>();

        loader.Load(@"C:\нет такой папки\нет.exe", _ => Assert.Fail("Значка у пропавшего файла быть не может"));
        loader.Load("\0", _ => Assert.Fail("Значка у испорченного пути быть не может"));
        loader.Load(Program, ready.Add);
        ui.Run(3);

        Assert.Single(ready);
        Assert.Single(ui.Senders.Distinct());
    }

    [Fact]
    public void New_size_reaches_requests_that_are_still_waiting()
    {
        var ui = new QueuedUi();
        using var loader = new IconLoader(ui);
        var ready = new List<ImageSource>();

        loader.Load(Program, ready.Add);
        loader.PixelSize = 48;
        ui.Run(2);

        Assert.Equal(48, Assert.IsAssignableFrom<BitmapSource>(Assert.Single(ready)).PixelWidth);
    }

    [Fact]
    public void Row_asks_for_its_icon_again_after_the_size_changes()
    {
        var ui = new QueuedUi();
        using var loader = new IconLoader(ui);
        var data = new RowData(Tree.Key(1), "a.exe", 0, 0, false, false, FreezeState.None, new ProcessMetrics(), "", Program);
        var row = new ProcessRow(data.Key, loader);
        row.PropertyChanged += (_, e) =>
        {
            // Так делает привязка: узнала об изменении и перечитала
            if (e.PropertyName == nameof(row.Icon))
                _ = row.Icon;
        };

        row.Update(data);
        Assert.Null(row.Icon);
        ui.Run(1);
        Assert.Equal(16, ((BitmapSource)row.Icon!).PixelWidth);

        loader.PixelSize = 32;
        row.Update(data);
        ui.Run(1);
        Assert.Equal(32, ((BitmapSource)row.Icon!).PixelWidth);
    }

    /// <summary>Очередь потока интерфейса, которую тест разбирает сам.</summary>
    private sealed class QueuedUi : IUiThread
    {
        private readonly BlockingCollection<Action> _actions = [];

        public ConcurrentQueue<int> Senders { get; } = [];

        public void Post(Action action)
        {
            Senders.Enqueue(Environment.CurrentManagedThreadId);
            _actions.Add(action);
        }

        public void Run(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(_actions.TryTake(out var action, TimeSpan.FromSeconds(20)), "Значок так и не пришёл");
                action();
            }
        }
    }
}
