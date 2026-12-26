using System.Collections.Concurrent;
using Vahter.App.Focus;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Core.Usage;
using Vahter.Tests.Shared;

namespace Vahter.App.Tests;

public sealed class FocusReporterTests : IDisposable
{
    private static readonly ProcessKey Browser = new(10, 1000);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private readonly SteppedTime _time = new();
    private readonly FakeSource _source = new();
    private readonly FakeService _service = new();

    public void Dispose() => _service.Dispose();

    [Fact]
    public async Task Service_hears_about_the_window_every_half_a_minute()
    {
        await using var reporter = Start();
        var start = _time.Now;
        Watch(Browser, seconds: 30);
        var first = await _service.NextAsync();
        Watch(Browser, seconds: 30);
        var second = await _service.NextAsync();

        Assert.True(_source.IsStarted);
        Assert.Equal([new FocusInterval(start, start + (25 * Second), Browser)], first);
        Assert.Equal([new FocusInterval(start + (25 * Second), start + (55 * Second), Browser)], second);
    }

    [Fact]
    public async Task Silent_service_gets_everything_later()
    {
        await using var reporter = Start();
        var start = _time.Now;
        _service.Answer = _ => new ErrorResponse(1, ServiceError.Unavailable);
        Watch(Browser, seconds: 30);
        await _service.NextAsync();
        _service.Answer = FakeService.Accept;
        Watch(Browser, seconds: 30);

        Assert.Equal([new FocusInterval(start, start + (55 * Second), Browser)], await _service.NextAsync());
    }

    [Fact]
    public async Task Many_switches_go_in_several_requests()
    {
        await using var reporter = Start();
        for (var i = 0; i < 300; i++)
        {
            _source.See(FocusSample.Of(new ProcessKey(10 + (i % 2), 1)));
            _time.Advance(Second / 10);
        }

        // 300 наблюдений это 299 отрезков
        for (var left = 299; left > 0; left -= IpcProtocol.MaxFocusIntervals)
            Assert.Equal(Math.Min(left, IpcProtocol.MaxFocusIntervals), (await _service.NextAsync()).Count);
    }

    [Fact]
    public async Task Refused_report_does_not_block_the_next_one()
    {
        await using var reporter = Start();
        _service.Answer = _ => new ErrorResponse(1, ServiceError.BadRequest);
        Watch(Browser, seconds: 30);
        var refused = await _service.NextAsync();
        _service.Answer = FakeService.Accept;
        Watch(Browser, seconds: 30);

        Assert.Equal(refused[^1].ToUtc, (await _service.NextAsync())[0].FromUtc);
    }

    [Fact]
    public async Task Last_seconds_are_told_on_exit()
    {
        var reporter = Start();
        var start = _time.Now;
        Watch(Browser, seconds: 10);
        await reporter.DisposeAsync();
        _source.See(FocusSample.Of(Browser));

        Assert.Equal([new FocusInterval(start, start + (5 * Second), Browser)], await _service.NextAsync());
        Assert.False(_source.HasListeners);
    }

    [Fact]
    public async Task Hung_service_does_not_hold_the_exit()
    {
        var reporter = Start();
        Watch(Browser, seconds: 10);
        _service.Hangs = true;
        var exit = reporter.DisposeAsync().AsTask();
        await _service.NextAsync();
        _time.Advance(Second);

        await exit.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private FocusReporter Start()
    {
        var reporter = new FocusReporter(_source, _service, _time);
        reporter.Start();
        reporter.Start();

        // Цикл завёл свой первый таймер: иначе тест сдвинул бы часы раньше него
        _time.Advance(TimeSpan.Zero);
        return reporter;
    }

    private void Watch(ProcessKey key, int seconds)
    {
        for (var i = 0; i < seconds; i += 5)
        {
            _source.See(FocusSample.Of(key));
            _time.Advance(5 * Second);
        }
    }

    private sealed class FakeSource : IFocusSource
    {
        public event Action<FocusSample>? Observed;

        public bool IsStarted { get; private set; }

        public bool HasListeners => Observed is not null;

        public void Start() => IsStarted = true;

        public void See(FocusSample sample) => Observed?.Invoke(sample);
    }

    private sealed class FakeService : IServiceClient, IDisposable
    {
        private readonly BlockingCollection<IReadOnlyList<FocusInterval>> _reports = [];

        public volatile Func<ReportFocusRequest, ServiceResponse> Answer = Accept;

        public volatile bool Hangs;

        public static FocusResponse Accept(ReportFocusRequest request) => new FocusResponse(request.Id, request.Intervals.Count);

        public Task<IReadOnlyList<FocusInterval>> NextAsync() => Task.Run(() =>
            _reports.TryTake(out var report, TimeSpan.FromSeconds(30)) ? report : throw new TimeoutException("Отчёт не пришёл"));

        public async Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancellationToken)
        {
            var report = Assert.IsType<ReportFocusRequest>(request);
            var answer = Answer(report);
            _reports.Add(report.Intervals, CancellationToken.None);
            if (Hangs)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return answer;
        }

        public void Dispose() => _reports.Dispose();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
