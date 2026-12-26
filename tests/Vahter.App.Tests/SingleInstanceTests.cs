using System.Security.AccessControl;
using System.Security.Principal;
using Vahter.App.Shell;

namespace Vahter.App.Tests;

public sealed class SingleInstanceTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly string _name = $"Vahter.Tests.{Guid.NewGuid():N}";

    [Fact]
    public void Second_start_asks_the_first_to_show_and_leaves()
    {
        using var shown = new SemaphoreSlim(0);
        Assert.Equal(StartOutcome.First, Start(TimeSpan.Zero, out var first));

        // Просьба не теряется, даже если первый ещё не успел создать окно
        Assert.Equal(StartOutcome.ShownByFirst, StartElsewhere(Limit));
        first!.OnShowRequested(() => shown.Release());
        Assert.True(shown.Wait(Limit, TestContext.Current.CancellationToken));

        Assert.Equal(StartOutcome.ShownByFirst, StartElsewhere(Limit));
        Assert.True(shown.Wait(Limit, TestContext.Current.CancellationToken));

        first.Dispose();
        Assert.Equal(StartOutcome.First, StartElsewhere(TimeSpan.Zero));
    }

    [Fact]
    public void Start_with_windows_does_not_disturb_the_open_window()
    {
        using var shown = new SemaphoreSlim(0);
        Assert.Equal(StartOutcome.First, Start(TimeSpan.Zero, out var first));
        first!.OnShowRequested(() => shown.Release());

        var outcome = StartOutcome.First;
        var second = new Thread(() => outcome = SingleInstance.TryStart(_name, TimeSpan.Zero, out _, isQuiet: true));
        second.Start();
        Assert.True(second.Join(Limit));
        Assert.Equal(StartOutcome.Unreachable, outcome);

        // Обычный запуск после него слышен как прежде, и просьба одна
        Assert.Equal(StartOutcome.ShownByFirst, StartElsewhere(Limit));
        Assert.True(shown.Wait(Limit, TestContext.Current.CancellationToken));
        Assert.Equal(0, shown.CurrentCount);
        first.Dispose();
    }

    [Fact]
    public void Start_during_the_exit_of_the_first_waits_for_it()
    {
        Assert.Equal(StartOutcome.First, Start(TimeSpan.Zero, out var first));
        first!.StopListening();
        Assert.Equal(StartOutcome.Unreachable, StartElsewhere(TimeSpan.Zero));

        var outcome = StartOutcome.Unreachable;
        var second = new Thread(() => outcome = Start(Limit, out _));
        second.Start();
        Thread.Sleep(100);
        first.Dispose();

        Assert.True(second.Join(Limit));
        Assert.Equal(StartOutcome.First, outcome);
    }

    [Fact]
    public void Crash_of_the_first_does_not_block_the_next_start()
    {
        // Поток завершается, не отпустив мьютекс: так же он остаётся после падения процесса
        SingleInstance? lost = null;
        var crashed = new Thread(() => Start(TimeSpan.Zero, out lost));
        crashed.Start();
        Assert.True(crashed.Join(Limit));
        lost!.StopListening();

        // Join возвращается чуть раньше, чем Windows освобождает мьютекс потока, поэтому с запасом, как и в приложении
        Assert.Equal(StartOutcome.First, Start(Limit, out var next));
        next!.Dispose();
    }

    [Fact]
    public void Mutex_that_cannot_be_opened_means_already_running()
    {
        // Так выглядит экземпляр, запущенный от администратора
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Deny));
        using var foreign = MutexAcl.Create(false, $@"Local\{_name}", out _, security);

        Assert.Equal(StartOutcome.Unreachable, Start(TimeSpan.Zero, out var instance));
        Assert.Null(instance);
    }

    private StartOutcome Start(TimeSpan patience, out SingleInstance? instance) =>
        SingleInstance.TryStart(_name, patience, out instance);

    /// <summary>В другом потоке: своему потоку Windows отдала бы мьютекс повторно.</summary>
    private StartOutcome StartElsewhere(TimeSpan patience)
    {
        var outcome = StartOutcome.Unreachable;
        var thread = new Thread(() =>
        {
            outcome = Start(patience, out var instance);
            instance?.Dispose();
        });
        thread.Start();
        Assert.True(thread.Join(Limit * 2));
        return outcome;
    }
}
