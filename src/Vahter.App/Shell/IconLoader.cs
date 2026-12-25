using System.Drawing;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vahter.App.Lists;

namespace Vahter.App.Shell;

/// <summary>Достаёт значки программ по одному в фоне и держит только маленькие картинки.</summary>
public sealed class IconLoader : IIconLoader, IDisposable
{
    private const int MaxCached = 300;

    private readonly IUiThread _ui;
    private readonly Channel<(string Path, int Size)> _queue =
        Channel.CreateUnbounded<(string Path, int Size)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Action<ImageSource>>> _waiting = new(StringComparer.OrdinalIgnoreCase);

    public IconLoader(IUiThread ui)
    {
        _ui = ui;

        // Свой поток, а не пул: WPF заводит Dispatcher каждому потоку, в котором создана картинка
        new Thread(ReadQueue) { IsBackground = true, Name = "Icons" }.Start();
    }

    /// <summary>
    /// Сторона значка в точках экрана: зависит от масштаба. Менять из потока интерфейса.
    /// Картинки прежнего размера забываются, строки сами просят новые при следующем кадре.
    /// </summary>
    public int PixelSize
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            _cache.Clear();
        }
    } = 16;

    public void Load(string path, Action<ImageSource> ready)
    {
        if (_cache.TryGetValue(path, out var known))
        {
            if (known is not null)
                ready(known);
            return;
        }

        if (_waiting.TryGetValue(path, out var waiting))
        {
            waiting.Add(ready);
            return;
        }

        _waiting[path] = [ready];
        _queue.Writer.TryWrite((path, PixelSize));
    }

    public void Dispose() => _queue.Writer.TryComplete();

    private void ReadQueue()
    {
        while (_queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (_queue.Reader.TryRead(out var request))
            {
                var (path, size) = request;
                var image = Extract(path, size);
                _ui.Post(() => Deliver(path, size, image));
            }
        }
    }

    private void Deliver(string path, int size, BitmapSource? image)
    {
        if (size != PixelSize)
        {
            // Масштаб сменился, пока картинка готовилась
            _queue.Writer.TryWrite((path, PixelSize));
            return;
        }

        if (_cache.Count >= MaxCached)
            _cache.Clear();
        _cache[path] = image;

        if (_waiting.Remove(path, out var waiting) && image is not null)
            waiting.ForEach(ready => ready(image));
    }

    private static BitmapSource? Extract(string path, int size)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(path);
            if (icon is null)
                return null;

            var image = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(size, size));
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            // Нет прав, файл удалён или испорчен: останется общий значок, а очередь пойдёт дальше
            return null;
        }
    }
}
