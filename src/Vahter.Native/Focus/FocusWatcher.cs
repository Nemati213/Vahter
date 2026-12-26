using System.ComponentModel;
using Vahter.Core.Usage;
using Windows.Win32;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Vahter.Native.Focus;

/// <summary>
/// Следит за активным окном: Windows сообщает о смене сама, а раз в несколько секунд состояние сверяется, потому что
/// сообщение может потеряться. Работает в своём потоке: событиям нужна очередь сообщений.
/// </summary>
public sealed class FocusWatcher : IFocusSource, IDisposable
{
    private const uint CheckMilliseconds = 5000;

    // У приложений из Магазина в первый миг рамка ещё пустая
    private const uint RetryMilliseconds = 1000;

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly ForegroundReader _reader = new();
    private Thread? _thread;
    private uint _threadId;
    private nuint _timer;
    private bool _disposed;

    public event Action<FocusSample>? Observed;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
                return;

            _thread = new Thread(Run) { IsBackground = true, Name = "Vahter.Focus" };
            _thread.Start();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_thread is not null)
            {
                _ready.Wait();
                PInvoke.PostThreadMessage(_threadId, PInvoke.WM_QUIT, 0, 0);

                // Из обработчика ждать нельзя: поток стоит на этом же вызове
                if (_thread != Thread.CurrentThread)
                    _thread.Join();
            }

            _ready.Dispose();
        }
    }

    private unsafe void Run()
    {
        // Очередь появляется при первом обращении. До этого WM_QUIT послать некуда
        PInvoke.PeekMessage(out _, default, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);
        _threadId = PInvoke.GetCurrentThreadId();
        _ready.Set();

        // Делегат должен дожить до снятия подписки, иначе Windows позовёт уже собранный мусор
        WINEVENTPROC onForeground = (_, _, _, _, _, _, _) => Observe();
        using var hook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND, null, onForeground, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);
        Observe();
        while (PInvoke.GetMessage(out var message, default, 0, 0) > 0)
        {
            if (message.message == PInvoke.WM_TIMER)
                Observe();
            else
                PInvoke.DispatchMessage(&message);
        }

        PInvoke.KillTimer(default, _timer);
        hook.Dispose();
        GC.KeepAlive(onForeground);
    }

    private void Observe()
    {
        FocusSample sample;
        try
        {
            sample = _reader.Read();
        }
        catch (Exception error) when (error is Win32Exception or InvalidDataException or OutOfMemoryException)
        {
            // Не вышел снимок процессов: через секунду попробуем ещё раз
            sample = FocusSample.Unknown;
        }

        Observed?.Invoke(sample);

        // Тот же номер: прежний таймер заменяется, а не заводится второй
        _timer = PInvoke.SetTimer(default, _timer, sample.State == FocusState.Unknown ? RetryMilliseconds : CheckMilliseconds, null);
    }
}
