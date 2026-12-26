using System.Security.Principal;
using Microsoft.Extensions.Logging.Abstractions;
using Vahter.Core.Actions;
using Vahter.Core.History;
using Vahter.Core.Ipc;
using Vahter.Core.Journal;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;
using Vahter.Native;
using Vahter.Native.Events;
using Vahter.Native.Pipes;
using Vahter.Native.Tests;
using Vahter.Service.Recording;
using Vahter.Storage;

namespace Vahter.Service.Tests;

/// <summary>
/// Служба целиком: настоящие процессы, канал и база. Работает от имени того, кто запустил тесты, и под своим именем канала.
/// Действия только над подопытными, которых запустил сам тест.
/// </summary>
public sealed class ServiceTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private readonly TargetFolder _folder = new();
    private readonly string _pipe = $"Vahter.test.{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static TimeRange Around => new(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1));

    private string Data => Path.Combine(_folder.Root, "Data");

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Program_gets_into_the_history_with_both_times()
    {
        // Своя копия: время считается по файлу, а обычного подопытного могут запустить и соседние тесты
        var path = _folder.AddTarget("Program", "program.exe");
        ProcessKey key;
        await using (var service = Start())
        {
            var status = (await service.AskAsync<StatusResponse>(new GetStatusRequest(0))).Status;
            Assert.Equal((HistoryState.Ready, false, ProcessEventOrigin.Snapshots), (status.History, status.ActionsEnabled, status.Events));
            Assert.InRange(DateTime.UtcNow - status.StartedAtUtc, TimeSpan.Zero, Patience);

            using var target = TestTargetProcess.StartFile(path, "--memory", "200");
            key = target.Key;
            await WaitAsync(async () => await RowAsync(service, path) is not null);

            var now = DateTime.UtcNow;
            FocusInterval[] focus = [new(now.AddSeconds(-0.5), now, key), new(now, now.AddSeconds(0.1), new ProcessKey(1, 1))];
            Assert.Equal(1, (await service.AskAsync<FocusResponse>(new ReportFocusRequest(0, focus))).Accepted);

            // Окно засчитывается только вместе с временем самой программы, поэтому не сразу. За две секунды служба успевает
            // и снять нагрузку подопытного: отсчёт времени и снимок идут раз в секунду в одном цикле
            await WaitAsync(async () =>
                await RowAsync(service, path) is { } row && row.Active > TimeSpan.Zero && row.Running >= TimeSpan.FromSeconds(2));
        }

        await using var store = HistoryStore.Open(Path.Combine(Data, "history.db"), TimeProvider.System);
        var top = await store.Reader.GetTopAsync(Around, LoadKind.Memory, 500, Cancel);
        var load = Assert.Single(top.Rows, x => x.Key == key);
        Assert.Equal(path, load.ImagePath, ignoreCase: true);
        Assert.True(load.PeakPrivateBytes > 200L << 20);
        Assert.Single((await store.Usage.ReadAsync(Around, 500, Cancel)).Rows, x => IsProgram(x, path) && x.Active > TimeSpan.Zero);
    }

    [Fact]
    public async Task Actions_are_refused_until_they_are_allowed()
    {
        using var target = TestTargetProcess.Start();
        await using var service = Start();

        Assert.Equal(ServiceError.ActionsDisabled, (await service.AskAsync<ErrorResponse>(new KillRequest(0, target.Key, true))).Error);
        Assert.Equal(ServiceError.ActionsDisabled, (await service.AskAsync<ErrorResponse>(new ResumeRequest(0, target.Key))).Error);
        Assert.False(target.HasExited);
    }

    [Fact]
    public async Task Service_asks_the_policy_itself_and_writes_everything_down()
    {
        using var target = TestTargetProcess.Start("--children", "1");
        using var system = TestTargetProcess.StartFile(_folder.AddTarget(@"Windows\System32", "svchost.exe"));
        using var vahter = TestTargetProcess.StartFile(_folder.AddTarget("Vahter", "Vahter.App.exe"));
        await using var service = Start(allowActions: true);

        // Приложение клянётся, что человек подтвердил. Отказ этим не снять
        Assert.Equal(ActionResult.Refused(RefusalReason.ServiceHost), await ActAsync(new KillRequest(0, system.Key, true)));
        Assert.Equal(ActionResult.Refused(RefusalReason.Self), await ActAsync(new SuspendRequest(0, vahter.Key, true)));
        Assert.Equal(ActionResult.Refused(RefusalReason.Self), await ActAsync(new KillRequest(0, CurrentProcessKey.Get(), true)));
        Assert.Equal(ActionResult.AlreadyExited, await ActAsync(new KillRequest(0, target.Key with { CreateTime = 1 }, true)));
        Assert.Equal(ActionResult.Done, await ActAsync(new SetPriorityRequest(0, target.Key, ProcessPriority.BelowNormal, false)));
        var tree = (await service.AskAsync<TreeResponse>(new KillTreeRequest(0, target.Key, false))).Result;

        Assert.Equal(ActionResult.Done, tree.Root);
        Assert.Contains(target.Descendants[0], tree.Items.Select(x => x.Key));
        Assert.True(target.HasExited);
        Assert.False(system.HasExited);
        Assert.False(vahter.HasExited);

        // Запись в историю идёт следом за ответом, а не вместе с ним
        await WaitAsync(async () => (await JournalAsync()).Count == 6 + tree.Items.Count);
        Assert.Equal(
            [ActionOutcome.Refused, ActionOutcome.Refused, ActionOutcome.Refused, ActionOutcome.AlreadyExited, ActionOutcome.Done, ActionOutcome.Done],
            (await JournalAsync()).Reverse().Take(6).Select(x => x.Result.Outcome));
        Assert.Equal(6 + tree.Items.Count, (await File.ReadAllLinesAsync(Path.Combine(Data, "journal.jsonl"), Cancel)).Length);

        async Task<ActionResult> ActAsync(ServiceRequest request) => (await service.AskAsync<ActionResponse>(request)).Result;

        async Task<IReadOnlyList<Core.Journal.JournalEntry>> JournalAsync() =>
            (await service.AskAsync<ActionsResponse>(new GetActionsRequest(0, Around, 100))).Entries;
    }

    [Fact]
    public async Task Frozen_process_can_be_released_after_a_restart_without_permission()
    {
        using var target = TestTargetProcess.Start("--ticks");
        await using (var service = Start(allowActions: true))
            Assert.Equal(ActionResult.Done, (await service.AskAsync<ActionResponse>(new SuspendRequest(0, target.Key, false))).Result);
        Assert.True(target.TicksStand());

        await using (var service = Start())
        {
            Assert.IsType<ErrorResponse>(await service.Client.SendAsync(new SuspendRequest(0, target.Key, false), Cancel));
            Assert.Equal(ActionResult.Done, (await service.AskAsync<ActionResponse>(new ResumeRequest(0, target.Key))).Result);
        }

        Assert.True(target.TicksGrow());
    }

    [Fact]
    public async Task App_without_rights_gets_help_from_the_service()
    {
        using var target = TestTargetProcess.Start("--ticks");
        await using var service = Start(allowActions: true);
        using var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        var inspector = new ProcessInspector();
        var suspended = new JsonSuspendedProcessStore(Path.Combine(_folder.Root, "app-suspended.json"));

        // Всё настоящее, кроме прав: Windows будто бы не даёт приложению тронуть процесс
        var own = new ProcessController(
            new ProtectionPolicy(inspector, ProtectionContexts.Create()),
            new NoRights(),
            snapshots,
            inspector,
            new JsonLinesActionJournal(Path.Combine(_folder.Root, "app-journal.jsonl"), TimeProvider.System),
            suspended,
            TimeProvider.System);
        Assert.Equal(ActionResult.AccessDenied, own.Suspend(target.Key, ActionInitiator.User));
        var app = new ServiceAssistedController(own, service.Client, suspended, inspector, TimeProvider.System);

        Assert.Equal(ActionResult.Done, app.Suspend(target.Key, ActionInitiator.User));
        Assert.True(target.TicksStand());
        Assert.NotNull(suspended.Find(target.Key));

        Assert.Equal(ActionResult.Done, app.Resume(target.Key, ActionInitiator.User));
        Assert.True(target.TicksGrow());
        Assert.Empty(suspended.GetAll());

        Assert.Equal(ActionResult.Done, app.Kill(target.Key, ActionInitiator.User));
        Assert.True(target.HasExited);
    }

    private sealed class NoRights : IProcessAccess
    {
        private readonly ProcessAccess _access = new();

        public IVerifiedProcess? OpenVerified(ProcessKey key, ProcessRights rights) =>
            rights == ProcessRights.None ? _access.OpenVerified(key, rights) : new VerifiedProcess(key, null);
    }

    [Fact]
    public async Task Service_without_history_still_answers()
    {
        // На месте файла папка: такую базу не открыть
        DataFolder.Prepare(Data);
        Directory.CreateDirectory(Path.Combine(Data, "history.db"));
        await using var service = Start();

        Assert.Equal(HistoryState.Unavailable, (await service.AskAsync<StatusResponse>(new GetStatusRequest(0))).Status.History);
        foreach (var request in new ServiceRequest[]
        {
            new GetUsageRequest(0, Around),
            new GetTopConsumersRequest(0, Around, LoadKind.Cpu, 10),
            new ReportFocusRequest(0, [new(DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow, null)]),
        })
        {
            Assert.Equal(ServiceError.HistoryUnavailable, (await service.AskAsync<ErrorResponse>(request)).Error);
        }
    }

    [Fact]
    public async Task Taken_name_stops_the_service()
    {
        await using var first = Start();

        await using var windows = Sources();
        await Assert.ThrowsAsync<IOException>(() => RunAsync(windows.Sources, Path.Combine(_folder.Root, "Other"), false, Cancel));
    }

    private static bool IsProgram(UsageRow row, string path) => row.Program.Path.Equals(path, StringComparison.OrdinalIgnoreCase);

    private static async Task<UsageRow?> RowAsync(RunningService service, string path) =>
        (await service.AskAsync<UsageResponse>(new GetUsageRequest(0, Around))).Report.Rows.FirstOrDefault(x => IsProgram(x, path));

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow + Patience;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, "Не дождались");
            await Task.Delay(200, Cancel);
        }
    }

    /// <summary>Настоящие источники, но без сеанса событий Windows: его имя может занимать настоящая служба.</summary>
    private static OwnedSources Sources()
    {
        var snapshots = new NtProcessSnapshotSource(TimeProvider.System);
        var windows = WindowsSources.Open(TimeProvider.System);
        return new OwnedSources(
            windows with { OpenEvents = () => (new SnapshotEventSource(snapshots, TimeProvider.System), null) }, windows, snapshots);
    }

    private Task RunAsync(WindowsSources windows, string data, bool allowActions, CancellationToken stop) => ServiceCore.RunAsync(
        new ServiceSettings(Me.Value, data, allowActions),
        windows,
        ProtectionContexts.Create() with
        {
            // Настоящая служба работает в нулевом сеансе, а не там, где пользователь
            SessionId = 0,
            WindowsDirectory = _folder.WindowsDirectory,
            VahterDirectory = Path.Combine(_folder.Root, "Vahter"),
        },
        new PipeServer(_pipe, Me.Value, TimeProvider.System),
        TimeProvider.System,
        NullLogger.Instance,
        stop);

    private RunningService Start(bool allowActions = false)
    {
        var windows = Sources();
        var stop = new CancellationTokenSource();
        return new RunningService(
            windows,
            stop,
            RunAsync(windows.Sources, Data, allowActions, stop.Token),
            new PipeClient(_pipe, pipe => VahterService.IsOwnedBy(pipe, Me), TimeProvider.System));
    }

    private sealed record OwnedSources(WindowsSources Sources, params IDisposable[] Owned) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Array.ForEach(Owned, x => x.Dispose());
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RunningService(OwnedSources windows, CancellationTokenSource stop, Task running, PipeClient client) : IAsyncDisposable
    {
        public PipeClient Client => client;

        public async Task<T> AskAsync<T>(ServiceRequest request)
            where T : ServiceResponse =>
            Assert.IsType<T>(await client.SendAsync(request, Cancel));

        public async ValueTask DisposeAsync()
        {
            await client.DisposeAsync();
            await stop.CancelAsync();
            await running.WaitAsync(Patience, CancellationToken.None);
            await windows.DisposeAsync();
            stop.Dispose();
        }
    }
}
