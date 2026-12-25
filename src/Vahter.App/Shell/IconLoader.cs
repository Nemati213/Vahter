using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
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
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Action<ImageSource>>> _waiting = new(StringComparer.OrdinalIgnoreCase);

    public IconLoader(IUiThread ui)
    {
        _ui = ui;
        _ = Task.Run(ReadQueueAsync);
    }

    /// <summary>Сторона значка в точках экрана: зависит от масштаба.</summary>
    public int PixelSize { get; set; } = 16;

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
        _queue.Writer.TryWrite(path);
    }

    public void Dispose() => _queue.Writer.TryComplete();

    private async Task ReadQueueAsync()
    {
        await foreach (var path in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var image = Extract(path, PixelSize);
            _ui.Post(() => Deliver(path, image));
        }
    }

    private void Deliver(string path, BitmapSource? image)
    {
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
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException
            or Win32Exception or ExternalException or NotSupportedException)
        {
            // Нет прав или файл уже удалён: останется общий значок
            return null;
        }
    }
}
