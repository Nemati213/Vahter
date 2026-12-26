using System.Collections.Concurrent;
using Vahter.Core.Usage;
using Vahter.Native.Focus;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Vahter.Native.Tests.Focus;

/// <summary>Окна здесь только читаются. Ни одно не создаётся, не закрывается и не выводится вперёд.</summary>
public sealed class FocusTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public void Every_window_on_the_desktop_belongs_to_a_living_process()
    {
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        var reader = new ForegroundReader();
        var (programs, nobody, unknown) = (0, 0, 0);
        foreach (var window in Windows(null))
        {
            var sample = reader.Read(window);
            switch (sample.State)
            {
                case FocusState.Program:
                    programs++;
                    var owner = snapshots.Capture().Processes.FirstOrDefault(x => x.Key.Pid == sample.Key.Pid);
                    if (owner is null)
                        continue;
                    Assert.Equal(owner.Key, sample.Key);
                    break;
                case FocusState.Nobody:
                    nobody++;
                    break;
                default:
                    unknown++;
                    break;
            }
        }

        output.WriteLine($"Программы {programs}, никто {nobody}, неизвестно {unknown}");
        Assert.SkipWhen(programs + nobody == 0, "Рабочего стола нет");
    }

    [Theory]
    [InlineData("Progman")]
    [InlineData("Shell_TrayWnd")]
    public void Desktop_and_taskbar_are_nobody(string className)
    {
        var windows = Windows(className).ToList();
        Assert.SkipWhen(windows.Count == 0, "Проводник не запущен");

        Assert.All(windows, x => Assert.Equal(FocusSample.Nobody, new ForegroundReader().Read(x)));
    }

    [Fact]
    public void Frame_never_takes_the_time_of_its_program()
    {
        var frames = Windows("ApplicationFrameWindow").ToList();
        Assert.SkipWhen(frames.Count == 0, "Приложения из Магазина не открыты");

        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        var host = snapshots.Capture().Processes.Where(x => x.ImageName.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)).Select(x => x.Key).ToHashSet();
        Assert.All(frames, x => Assert.DoesNotContain(new ForegroundReader().Read(x).Key, host));
    }

    [Fact]
    public void Closed_window_is_unknown() => Assert.Equal(FocusSample.Unknown, new ForegroundReader().Read(new HWND(0x7FFFFFFE)));

    [Fact]
    public void Windows_tells_whether_the_display_is_on() =>
        Assert.True(SpinWait.SpinUntil(() => DisplayState.IsKnown, Patience));

    [Fact]
    public void Watcher_speaks_at_once_and_is_silent_after_dispose()
    {
        var samples = new ConcurrentQueue<(FocusSample Sample, int Thread)>();
        var watcher = new FocusWatcher();
        watcher.Observed += x => samples.Enqueue((x, Environment.CurrentManagedThreadId));
        watcher.Start();
        watcher.Start();
        Assert.True(SpinWait.SpinUntil(() => !samples.IsEmpty, Patience));

        watcher.Dispose();
        watcher.Dispose();
        var count = samples.Count;
        Thread.Sleep(1500);

        Assert.Equal(count, samples.Count);
        Assert.Single(samples.Select(x => x.Thread).Distinct());
        Assert.DoesNotContain(samples, x => x.Thread == Environment.CurrentManagedThreadId);
        Assert.Throws<ObjectDisposedException>(watcher.Start);
    }

    [Fact]
    public void Watcher_may_be_disposed_from_its_own_event_or_before_the_start()
    {
        new FocusWatcher().Dispose();

        using var done = new ManualResetEventSlim();
        var watcher = new FocusWatcher();
        watcher.Observed += _ =>
        {
            watcher.Dispose();
            done.Set();
        };
        watcher.Start();

        Assert.True(done.Wait(Patience, TestContext.Current.CancellationToken));
    }

    private static IEnumerable<HWND> Windows(string? className)
    {
        for (var window = Next(default); !window.IsNull; window = Next(window))
            yield return window;

        HWND Next(HWND after) => PInvoke.FindWindowEx(default, after, className!, null!);
    }
}
