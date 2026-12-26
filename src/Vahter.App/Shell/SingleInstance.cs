using System.Diagnostics.CodeAnalysis;

namespace Vahter.App.Shell;

internal enum StartOutcome
{
    /// <summary>Этот экземпляр первый, можно работать.</summary>
    First,

    /// <summary>Vahter уже запущен и покажет своё окно.</summary>
    ShownByFirst,

    /// <summary>Vahter уже запущен, но попросить его не вышло: он работает от администратора или завис.</summary>
    Unreachable,
}

/// <summary>
/// Один Vahter на сеанс Windows: два затирали бы друг другу список замороженных.
/// Создавать и освобождать в одном потоке, иначе мьютекс не отпустить.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _listener;

    private SingleInstance(Mutex mutex, EventWaitHandle show)
    {
        _mutex = mutex;
        _show = show;
    }

    /// <param name="name">Общее имя для всех экземпляров.</param>
    /// <param name="patience">Сколько ждать прошлый экземпляр, если он как раз закрывается.</param>
    /// <param name="instance">Держать до самого конца работы.</param>
    /// <param name="isQuiet">Запустил не человек, а Windows: уже открытый Vahter ничего показывать не должен.</param>
    public static StartOutcome TryStart(string name, TimeSpan patience, out SingleInstance? instance, bool isQuiet = false)
    {
        instance = null;
        if (!TryOpenMutex($@"Local\{name}", out var mutex))
            return !isQuiet && TryAskToShow(name) ? StartOutcome.ShownByFirst : StartOutcome.Unreachable;

        // Сначала просьба, и только без ответа ожидание: событие исчезает раньше мьютекса, когда первый уже выходит
        if (!TryTake(mutex, TimeSpan.Zero))
        {
            var isAsked = !isQuiet && TryAskToShow(name);
            if (isAsked || !TryTake(mutex, patience))
            {
                mutex.Dispose();
                return isAsked ? StartOutcome.ShownByFirst : StartOutcome.Unreachable;
            }
        }

        try
        {
            instance = new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, ShowName(name)));
            return StartOutcome.First;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            return StartOutcome.Unreachable;
        }
    }

    /// <param name="show">Зовётся из фонового потока при каждой попытке запустить ещё один экземпляр.</param>
    public void OnShowRequested(Action show) =>
        _listener = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    /// <summary>Начался выход: показывать уже нечего, пусть новый экземпляр дождётся мьютекса.</summary>
    public void StopListening()
    {
        // Пока ожидание не снято, событие живо, и новый экземпляр решил бы, что его услышали
        using var isRemoved = new ManualResetEvent(false);
        if (_listener?.Unregister(isRemoved) == true)
            isRemoved.WaitOne(TimeSpan.FromSeconds(1));
        _show.Dispose();
    }

    public void Dispose()
    {
        StopListening();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    private static string ShowName(string name) => $@"Local\{name}.Show";

    private static bool TryOpenMutex(string name, [NotNullWhen(true)] out Mutex? mutex)
    {
        try
        {
            mutex = new Mutex(initiallyOwned: false, name);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Мьютекс есть, но чужой: первый экземпляр запущен от администратора
            mutex = null;
            return false;
        }
    }

    private static bool TryTake(Mutex mutex, TimeSpan patience)
    {
        try
        {
            return mutex.WaitOne(patience);
        }
        catch (AbandonedMutexException)
        {
            // Прошлый экземпляр упал. Мьютекс при этом уже наш
            return true;
        }
    }

    private static bool TryAskToShow(string name)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ShowName(name), out var show))
                return false;

            using (show)
                return show.Set();
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
