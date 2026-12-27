using Vahter.App.Resources;
using Vahter.Core.Desktop;

namespace Vahter.App.Shell;

public enum CloseAnswer
{
    Stay,
    Hide,
    Exit,
}

/// <summary>
/// Vahter у часов. Следит, чтобы значок был на месте, а если его не поставить, говорит об этом: невидимым Vahter
/// оставаться не должен. Вызывать из потока интерфейса.
/// </summary>
public sealed class TrayPresence : IDisposable
{
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    /// <summary>Сразу после входа в Windows панель задач появляется не мгновенно.</summary>
    internal const int MaxAttempts = 30;

    private readonly ITrayIcon _icon;
    private readonly IAppSettings _settings;
    private readonly IDialogs _dialogs;
    private readonly IUiThread _ui;
    private readonly TimeProvider _time;
    private ITimer? _retry;
    private int _attempts;
    private bool _disposed;

    public TrayPresence(ITrayIcon icon, IAppSettings settings, IDialogs dialogs, IUiThread ui, TimeProvider time)
    {
        _icon = icon;
        _settings = settings;
        _dialogs = dialogs;
        _ui = ui;
        _time = time;

        // Через очередь: событие приходит изнутри обработки сообщения Windows
        icon.OpenRequested += () => ui.Post(() => OpenRequested?.Invoke());
        icon.ExitRequested += () => ui.Post(() => ExitRequested?.Invoke());
        icon.Vanished += () => ui.Post(Start);
    }

    public event Action? OpenRequested;

    public event Action? ExitRequested;

    /// <summary>Значок поставить не удалось. Спрятанное окно пора вернуть.</summary>
    public event Action? Homeless;

    /// <summary>Окно можно прятать: вернуть его есть чем.</summary>
    public bool IsShown => _icon.IsShown;

    /// <summary>Человек уже знает, где искать Vahter, и спрашивать его не о чем.</summary>
    public bool IsExplained => _settings.IsTrayExplained;

    public void Start()
    {
        _attempts = 0;
        Attempt();
    }

    /// <summary>Перед первым уходом к часам объясняет, где искать Vahter. Уведомлению это не доверить: его могут не показать.</summary>
    public async Task<CloseAnswer> AskBeforeHidingAsync()
    {
        if (IsExplained)
            return CloseAnswer.Hide;

        var answer = await _dialogs.ExplainTrayAsync();
        if (answer != CloseAnswer.Stay)
            _settings.IsTrayExplained = true;
        return answer;
    }

    /// <summary>Окна нет, поэтому о нехватке памяти говорит значок.</summary>
    public void WarnAboutMemory(string text) => Notify(Strings.MemoryAlertTitle, text);

    /// <summary>Без значка не покажет ничего: сначала смотреть <see cref="IsShown"/>.</summary>
    public void Notify(string title, string text) => _icon.Notify(title, text);

    public void Dispose()
    {
        _disposed = true;
        _retry?.Dispose();
    }

    private void Attempt()
    {
        _retry?.Dispose();
        _retry = null;
        if (_disposed || _icon.TryShow(new TrayTexts(Strings.AppName, Strings.TrayOpen, Strings.TrayExit)))
            return;

        if (++_attempts >= MaxAttempts)
            Homeless?.Invoke();
        else
            _retry = _time.CreateTimer(_ => _ui.Post(Attempt), null, RetryInterval, Timeout.InfiniteTimeSpan);
    }
}
