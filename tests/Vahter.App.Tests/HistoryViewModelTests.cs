using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Vahter.App.Resources;
using Vahter.App.Shell;
using Vahter.App.ViewModels;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Tests.Shared;

namespace Vahter.App.Tests;

public sealed class HistoryViewModelTests : IDisposable
{
    private readonly SteppedTime _time = new();
    private readonly DemoService _service = new();
    private readonly QueuedUi _ui = new();
    private readonly HistoryViewModel _model;

    public HistoryViewModelTests() => _model = new HistoryViewModel(_service, new NoIcons(), _ui, _time);

    public void Dispose() => _model.Dispose();

    [Fact]
    public void Service_is_asked_only_while_the_page_is_open()
    {
        _model.KindIndex = 1;
        _model.PeriodIndex = 1;
        Assert.Empty(_service.Requests);

        Open();
        Forget();
        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => Asked<GetProcessHistoryRequest>().Any());

        _model.SetShown(false);
        Forget();
        _model.KindIndex = 0;
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public void Heaviest_process_is_shown_at_once()
    {
        Open();

        Assert.Equal(DemoService.Chrome, _model.Rows[0].Key);
        Assert.Same(_model.Rows[0], _model.Selected);
        Assert.Contains("chrome.exe", _model.ChartTitle, StringComparison.Ordinal);
        Assert.NotEmpty(_model.Chart!.Runs);
        Assert.StartsWith("Служба работает", _model.StatusText, StringComparison.Ordinal);
        Assert.StartsWith("Больше всего", _model.Readout, StringComparison.Ordinal);
        Assert.False(_model.IsStale);
    }

    [Theory]
    [InlineData(ServiceError.Unavailable, nameof(Strings.ServiceUnavailable))]
    [InlineData(ServiceError.UntrustedServer, nameof(Strings.ServiceUntrusted))]
    [InlineData(ServiceError.VersionMismatch, nameof(Strings.ServiceVersionMismatch))]
    [InlineData(ServiceError.HistoryUnavailable, nameof(Strings.ServiceHistoryUnavailable))]
    [InlineData(ServiceError.TooManyRequests, nameof(Strings.ServiceFailed))]
    public void Reason_is_told_in_words_until_the_service_answers(ServiceError error, string expected)
    {
        _service.Error = error;
        _model.SetShown(true);
        _ui.RunUntil(() => _model.Problem == Strings.ResourceManager.GetString(expected, CultureInfo.InvariantCulture));
        Assert.False(_model.IsReady);

        // Службу установили при открытом окне
        _service.Error = null;
        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => _model.IsReady);
        Assert.Equal("", _model.Problem);
    }

    [Theory]
    [InlineData(HistoryState.Unavailable, nameof(Strings.ServiceHistoryUnavailable))]
    [InlineData(HistoryState.CreatedByNewerVersion, nameof(Strings.ServiceHistoryNewer))]
    public void Broken_history_file_is_explained(HistoryState state, string expected)
    {
        _service.State = state;
        _model.SetShown(true);

        _ui.RunUntil(() => _model.Problem == Strings.ResourceManager.GetString(expected, CultureInfo.InvariantCulture));
        Assert.False(_model.IsReady);
    }

    [Fact]
    public void Silent_service_leaves_old_data_with_a_mark()
    {
        Open();
        var chart = _model.Chart;
        _service.Error = ServiceError.Unavailable;
        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => _model.IsStale);

        Assert.True(_model.IsReady);
        Assert.Same(chart, _model.Chart);
        Assert.Contains(Strings.ServiceUnavailable, _model.StatusText, StringComparison.Ordinal);

        _service.Error = null;
        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => !_model.IsStale);
    }

    [Fact]
    public void Picked_process_stays_picked()
    {
        Open();
        Pick(DemoService.Defender);

        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => Asked<GetTopConsumersRequest>().Count() == 2 && _ui.IsIdle);
        Assert.Equal(DemoService.Defender, _model.Selected?.Key);

        _model.KindIndex = 1;
        _ui.RunUntil(() => _model.Chart?.Kind == LoadKind.Memory);
        Assert.Equal(DemoService.Defender, _model.Selected?.Key);
        Assert.Contains("MsMpEng.exe", _model.ChartTitle, StringComparison.Ordinal);
    }

    [Fact]
    public void Held_arrow_asks_only_about_the_last_row()
    {
        Open();
        Forget();
        foreach (var row in _model.Rows.Skip(1))
            _model.Selected = row;
        _time.Expire(HistoryViewModel.PickDelay);
        _ui.RunUntil(() => _model.ChartTitle == _model.Rows[^1].SpokenName);

        Assert.Equal(_model.Rows[^1].Key, Assert.Single(Asked<GetProcessHistoryRequest>()).Key);
    }

    [Fact]
    public void Search_narrows_the_list_and_comes_back()
    {
        Open();
        var all = _model.Rows.Count;
        _model.Search = "msmp";
        Assert.Equal(DemoService.Defender, Assert.Single(_model.Rows).Key);
        _time.Expire(HistoryViewModel.PickDelay);
        _ui.RunUntil(() => _model.ChartTitle.Contains("MsMpEng.exe", StringComparison.Ordinal));

        _model.Search = "такого нет";
        Assert.Empty(_model.Rows);
        Assert.Empty(_model.Chart!.Runs);
        Assert.Contains("такого нет", _model.EmptyText, StringComparison.Ordinal);

        _model.Search = "";
        Assert.Equal(all, _model.Rows.Count);
        Assert.Equal(DemoService.Chrome, _model.Selected?.Key);
        _time.Expire(HistoryViewModel.PickDelay);
        _ui.RunUntil(() => _model.ChartTitle.Contains("chrome.exe", StringComparison.Ordinal));
        Assert.NotEmpty(_model.Chart.Runs);
    }

    [Fact]
    public void Arrows_walk_through_time_and_return_to_now()
    {
        Open();
        var now = _time.Now;
        Assert.Equal(new TimeRange(now.AddHours(-1), now), _model.Chart!.Range);
        Assert.False(_model.LaterCommand.CanExecute(null));

        _model.EarlierCommand.Execute(null);
        _ui.RunUntil(() => _model.Chart.Range == new TimeRange(now.AddHours(-2), now.AddHours(-1)));

        _model.LaterCommand.Execute(null);
        Assert.False(_model.LaterCommand.CanExecute(null));
        _ui.RunUntil(() => _model.Chart.Range.ToUtc == now);

        // Снова «сейчас»: дальше время идёт само
        _time.Advance(HistoryViewModel.RefreshInterval);
        _ui.RunUntil(() => _model.Chart.Range.ToUtc == _time.Now);
    }

    [Fact]
    public void Zoom_shows_the_hour_around_the_place()
    {
        _model.PeriodIndex = 1;
        Open();
        var place = _time.Now.AddHours(-5);
        _model.ZoomTo(place);
        _ui.RunUntil(() => _model.Chart!.Range == new TimeRange(place.AddMinutes(-30), place.AddMinutes(30)));

        Assert.Equal(0, _model.PeriodIndex);
        _model.ZoomTo(place);
        Assert.Equal(0, _model.PeriodIndex);
    }

    [Fact]
    public void Late_answer_to_an_old_question_is_dropped()
    {
        Open();
        var slow = new TaskCompletionSource();
        _service.Before = slow.Task;
        Forget();
        _model.KindIndex = 1;
        Assert.True(SpinWait.SpinUntil(() => !_service.Requests.IsEmpty, TimeSpan.FromSeconds(20)));
        _service.Before = null;
        _model.KindIndex = 2;
        _ui.RunUntil(() => _model.Chart?.Kind == LoadKind.Io);

        slow.SetResult();
        Assert.True(SpinWait.SpinUntil(() => !_ui.IsIdle, TimeSpan.FromSeconds(20)));
        _ui.RunUntil(() => _ui.IsIdle);
        Assert.Equal(LoadKind.Io, _model.Chart?.Kind);

        // Брошенный вопрос после первого же ответа не продолжается
        Assert.DoesNotContain(Asked<GetTopConsumersRequest>(), request => request.By == LoadKind.Memory);
    }

    [Fact]
    public void Cursor_tells_what_it_points_at()
    {
        Open();
        _model.Moment = _time.Now.AddMinutes(-50);
        Assert.Contains("в среднем", _model.Readout, StringComparison.Ordinal);

        _model.Moment = _time.Now.AddMinutes(-20);
        Assert.Contains("служба Vahter не работала", _model.Readout, StringComparison.Ordinal);

        _model.Moment = null;
        Assert.StartsWith("Больше всего", _model.Readout, StringComparison.Ordinal);
    }

    [Fact]
    public void Memory_shortages_are_counted()
    {
        _model.PeriodIndex = 1;
        Open();
        Assert.Contains("game.exe", _model.ShortageText, StringComparison.Ordinal);
        Assert.DoesNotContain("Последний", _model.ShortageText, StringComparison.Ordinal);

        _model.PeriodIndex = 2;
        _ui.RunUntil(() => _model.ShortageText.StartsWith("Памяти не хватало 7 раз. Последний", StringComparison.Ordinal));
    }

    [Fact]
    public void Something_is_always_chosen_in_both_switches()
    {
        _model.PeriodIndex = 2;
        _model.KindIndex = 1;
        _model.PeriodIndex = -1;
        _model.KindIndex = -1;

        Assert.Equal((2, 1), (_model.PeriodIndex, _model.KindIndex));
    }

    private void Open()
    {
        _model.SetShown(true);
        _ui.RunUntil(() => _model.IsReady);
    }

    private void Pick(Core.Processes.ProcessKey key)
    {
        _model.Selected = _model.Rows.Single(row => row.Key == key);
        _time.Expire(HistoryViewModel.PickDelay);
        _ui.RunUntil(() => _model.ChartTitle == _model.Selected.SpokenName);
    }

    private void Forget() => _service.Requests.Clear();

    private IEnumerable<T> Asked<T>() => _service.Requests.OfType<T>();

    /// <summary>Поток интерфейса это сам тест: ответы ждут, пока он их не заберёт.</summary>
    private sealed class QueuedUi : IUiThread
    {
        private readonly ConcurrentQueue<Action> _actions = [];

        public bool IsIdle => _actions.IsEmpty;

        public void Post(Action action) => _actions.Enqueue(action);

        public void RunUntil(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "Модель не дождалась ответа");
                if (_actions.TryDequeue(out var action))
                    action();
                else
                    Thread.Sleep(1);
            }
        }
    }
}
