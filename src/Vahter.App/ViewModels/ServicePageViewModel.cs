using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.Core.History;
using Vahter.Core.Ipc;

namespace Vahter.App.ViewModels;

/// <summary>
/// Страница, которую наполняет служба. Спрашивает её, только пока сама на экране. Служба не ответила:
/// прежние данные остаются с пометкой, а если их не было, вместо них причина словами.
/// </summary>
public abstract partial class ServicePageViewModel(IServiceClient client, IUiThread ui, TimeProvider time) : ObservableObject, IDisposable
{
    /// <summary>Служба пишет на диск раз в минуту, чаще спрашивать незачем.</summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);

    // Только для потока интерфейса
    private CancellationTokenSource _refreshing = new();
    private ITimer? _timer;
    private DateTime _shownUntil;

    /// <summary>true перед обновлением списка, false после: страница возвращает фокус на место.</summary>
    public event Action<bool>? RowsChanging;

    [ObservableProperty]
    public partial int PeriodIndex { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    /// <summary>Есть что показать. Иначе на странице только <see cref="Problem"/>.</summary>
    [ObservableProperty]
    public partial bool IsReady { get; private set; }

    [ObservableProperty]
    public partial string Problem { get; private set; } = Strings.ServiceAsking;

    /// <summary>Работает ли служба.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    /// <summary>Служба замолчала, и на экране прошлые данные.</summary>
    [ObservableProperty]
    public partial bool IsStale { get; private set; }

    [ObservableProperty]
    public partial string RangeText { get; protected set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; protected set; } = "";

    protected TimeProvider Time { get; } = time;

    protected DateTime Now => Time.GetUtcNow().UtcDateTime;

    /// <summary>Страницу открыли или закрыли. Закрытая службу не беспокоит.</summary>
    public void SetShown(bool isShown)
    {
        if (isShown == _timer is not null)
            return;

        _timer?.Dispose();
        _timer = null;
        if (!isShown)
        {
            _refreshing.Cancel();
            OnHidden();
            return;
        }

        _timer = Time.CreateTimer(_ => ui.Post(Refresh), null, RefreshInterval, RefreshInterval);
        Refresh();
    }

    public void Dispose()
    {
        SetShown(false);
        _refreshing.Dispose();
        GC.SuppressFinalize(this);
    }

    protected virtual void OnHidden()
    {
    }

    protected abstract bool CanGoEarlier();

    protected abstract bool CanGoLater();

    /// <param name="direction">-1 назад, 1 вперёд.</param>
    protected abstract void Move(int direction);

    /// <summary>
    /// Собирает вопрос в потоке интерфейса, а возвращённая работа идёт в фоне. Её итог показывают снова в потоке
    /// интерфейса, если к этому времени не спросили о другом.
    /// </summary>
    protected abstract Func<CancellationToken, Task<Action>> Ask();

    /// <summary>Сменился поиск: показать то же самое, но уже отобранное.</summary>
    protected abstract void ShowFound();

    protected void Refresh()
    {
        EarlierCommand.NotifyCanExecuteChanged();
        LaterCommand.NotifyCanExecuteChanged();
        if (_timer is null)
            return;

        var ask = Ask();
        Restart(ref _refreshing);
        var cancelled = _refreshing.Token;
        _ = Task.Run(async () => Post(await ask(cancelled).ConfigureAwait(false), cancelled));
    }

    protected static void Restart(ref CancellationTokenSource source)
    {
        source.Cancel();
        source.Dispose();
        source = new CancellationTokenSource();
    }

    protected void Post(Action action, CancellationToken cancelled) => ui.Post(() =>
    {
        if (!cancelled.IsCancellationRequested)
            action();
    });

    /// <summary>
    /// Начатый запрос не обрывает: вместе с ним оборвался бы канал. Но если страницу закрыли или спросили о другом,
    /// следующего уже не будет.
    /// </summary>
    protected async Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancelled) =>
        cancelled.IsCancellationRequested
            ? new ErrorResponse(request.Id, ServiceError.Unavailable)
            : await client.SendAsync(request, CancellationToken.None).ConfigureAwait(false);

    /// <returns>Состояние службы или причина, по которой истории нет.</returns>
    protected async Task<(ServiceStatus? Status, string? Problem)> AskStatusAsync(CancellationToken cancelled) =>
        await SendAsync(new GetStatusRequest(1), cancelled).ConfigureAwait(false) switch
        {
            StatusResponse { Status: { History: HistoryState.Ready } status } => (status, null),
            StatusResponse { Status.History: HistoryState.CreatedByNewerVersion } => (null, Strings.ServiceHistoryNewer),
            StatusResponse => (null, Strings.ServiceHistoryUnavailable),
            var refusal => (null, Explain(refusal)),
        };

    protected static string Explain(ServiceResponse response) => (response as ErrorResponse)?.Error switch
    {
        ServiceError.Unavailable => Strings.ServiceUnavailable,
        ServiceError.UntrustedServer => Strings.ServiceUntrusted,
        ServiceError.VersionMismatch => Strings.ServiceVersionMismatch,
        ServiceError.HistoryUnavailable => Strings.ServiceHistoryUnavailable,
        _ => Strings.ServiceFailed,
    };

    /// <param name="shownUntil">По какое время данные: о нём скажут, если служба замолчит.</param>
    protected void ShowReady(ServiceStatus status, DateTime shownUntil)
    {
        ArgumentNullException.ThrowIfNull(status);
        _shownUntil = shownUntil;
        IsReady = true;
        IsStale = false;
        Problem = "";
        var working = Format.Text(Strings.ServiceWorking, MomentText(status.StartedAtUtc), Format.Bytes(status.HistoryBytes));
        StatusText = status.Events == ProcessEventOrigin.Etw ? working : Format.Text(Strings.ServiceWorkingRoughly, working);
    }

    protected void ShowProblem(string problem)
    {
        Problem = problem;
        if (!IsReady)
            return;
        IsStale = true;
        StatusText = Format.Text(Strings.ServiceStale, MomentText(_shownUntil), problem);
    }

    /// <summary>Меняет строки так, чтобы страница не потеряла фокус.</summary>
    protected void ChangeRows(Action change)
    {
        ArgumentNullException.ThrowIfNull(change);
        RowsChanging?.Invoke(true);
        change();
        RowsChanging?.Invoke(false);
    }

    protected DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, Time.LocalTimeZone);

    protected string MomentText(DateTime utc) => Format.Moment(ToLocal(utc), ToLocal(Now));

    [RelayCommand(CanExecute = nameof(CanGoEarlier))]
    private void Earlier()
    {
        Move(-1);
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanGoLater))]
    private void Later()
    {
        Move(1);
        Refresh();
    }

    // Ctrl и щелчок снимают выбор в списке, а здесь что-то одно выбрано всегда
    partial void OnPeriodIndexChanged(int oldValue, int newValue)
    {
        if (newValue < 0)
            PeriodIndex = oldValue;
        else if (oldValue >= 0)
            Refresh();
    }

    partial void OnSearchChanged(string value) => ShowFound();
}
