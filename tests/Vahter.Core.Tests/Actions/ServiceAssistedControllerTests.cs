using Vahter.Core.Actions;
using Vahter.Core.Ipc;
using Vahter.Core.Processes;
using Vahter.Core.Protection;
using Vahter.Core.Suspension;

namespace Vahter.Core.Tests.Actions;

public sealed class ServiceAssistedControllerTests : IAsyncDisposable
{
    private static readonly ProcessKey Key = new(500, 1);
    private static readonly ProcessKey Child = new(501, 2);
    private static readonly ProcessKey Other = new(502, 3);

    private readonly FakeOwn _own = new();
    private readonly FakeService _service = new();
    private readonly FakeStore _suspended = new();
    private readonly FakeInspector _inspector = new();
    private readonly ServiceAssistedController _controller;

    public ServiceAssistedControllerTests() =>
        _controller = new ServiceAssistedController(_own, _service, _suspended, _inspector, TimeProvider.System);

    public ValueTask DisposeAsync() => _service.DisposeAsync();

    public static TheoryData<ActionResult> FinalAnswers =>
    [
        ActionResult.Done,
        ActionResult.AlreadyExited,
        ActionResult.Failed(5),
        ActionResult.Refused(RefusalReason.Critical),
        ActionResult.Refused(RefusalReason.SystemOwned),
        ActionResult.NeedsConfirmation(RefusalReason.Explorer),
    ];

    [Theory]
    [MemberData(nameof(FinalAnswers))]
    public void Service_is_not_asked_unless_rights_were_missing(ActionResult own)
    {
        _own.Answer = own;
        _own.Tree = new TreeResult(own, []);

        Assert.Equal(own, _controller.Kill(Key, ActionInitiator.User));
        Assert.Equal(own, _controller.Suspend(Key, ActionInitiator.User));
        Assert.Equal(own, _controller.Resume(Key, ActionInitiator.User));
        Assert.Equal(own, _controller.SetPriority(Key, ProcessPriority.Idle, ActionInitiator.User));
        Assert.Equal(own, _controller.SetAffinity(Key, 1, ActionInitiator.User));
        Assert.Equal(own, _controller.KillTree(Key, ActionInitiator.User).Root);
        Assert.Empty(_service.Asked);
        Assert.Empty(_suspended.Items);
    }

    [Fact]
    public void Denied_action_goes_to_the_service_with_the_same_words()
    {
        _controller.Kill(Key, ActionInitiator.User, confirmed: true);
        _controller.SetPriority(Key, ProcessPriority.Idle, ActionInitiator.User);
        _controller.SetAffinity(Key, 6, ActionInitiator.User, confirmed: true);
        _controller.Resume(Key, ActionInitiator.User);

        Assert.Equal(
            [
                new KillRequest(1, Key, Confirmed: true),
                new SetPriorityRequest(1, Key, ProcessPriority.Idle, Confirmed: false),
                new SetAffinityRequest(1, Key, 6, Confirmed: true),
                new ResumeRequest(1, Key),
            ],
            _service.Asked);
    }

    [Theory]
    [InlineData(ServiceError.ActionsDisabled)]
    [InlineData(ServiceError.Unavailable)]
    [InlineData(ServiceError.UntrustedServer)]
    [InlineData(ServiceError.TooManyRequests)]
    public void Without_help_the_answer_stays_the_same(ServiceError error)
    {
        _service.Answer = request => new ErrorResponse(request.Id, error);
        _own.Tree = new TreeResult(ActionResult.AccessDenied, []);

        Assert.Equal(ActionResult.AccessDenied, _controller.Kill(Key, ActionInitiator.User));
        Assert.Equal(ActionResult.AccessDenied, _controller.Suspend(Key, ActionInitiator.User));
        Assert.Equal(ActionResult.AccessDenied, _controller.KillTree(Key, ActionInitiator.User).Root);
        Assert.Empty(_suspended.Items);
    }

    [Fact]
    public void Refusal_of_the_service_reaches_the_person()
    {
        _service.Answer = request => new ActionResponse(request.Id, ActionResult.Refused(RefusalReason.SystemOwned));

        Assert.Equal(ActionResult.Refused(RefusalReason.SystemOwned), _controller.Kill(Key, ActionInitiator.User));
        Assert.Equal(ActionResult.Refused(RefusalReason.SystemOwned), _controller.Suspend(Key, ActionInitiator.User));
        Assert.Empty(_suspended.Items);
    }

    [Fact]
    public void Frozen_by_the_service_is_remembered_by_the_app()
    {
        _service.Answer = request =>
        {
            // Запись есть уже к этому времени: сбой посреди просьбы процесс не потеряет
            Assert.NotNull(_suspended.Find(Key));
            return new ActionResponse(request.Id, ActionResult.Done);
        };
        Assert.Equal(ActionResult.Done, _controller.Suspend(Key, ActionInitiator.User));
        Assert.Equal(("app.exe", 1), (_suspended.Find(Key)!.ImageName, _suspended.Find(Key)!.Count));

        Assert.Equal(ActionResult.Done, _controller.Resume(Key, ActionInitiator.User));
        Assert.Empty(_suspended.Items);
    }

    [Fact]
    public void Failed_resume_does_not_forget_the_frozen()
    {
        _controller.Suspend(Key, ActionInitiator.User);
        _service.Answer = request => new ErrorResponse(request.Id, ServiceError.Unavailable);

        Assert.Equal(ActionResult.AccessDenied, _controller.Resume(Key, ActionInitiator.User));
        Assert.NotNull(_suspended.Find(Key));

        // Повторная заморозка с отказом прежнюю запись тоже не стирает
        Assert.Equal(ActionResult.AccessDenied, _controller.Suspend(Key, ActionInitiator.User));
        Assert.NotNull(_suspended.Find(Key));
    }

    [Fact]
    public void Nothing_is_frozen_when_it_cannot_be_written_down()
    {
        _suspended.IsBroken = true;

        Assert.Equal(ActionOutcome.Failed, _controller.Suspend(Key, ActionInitiator.User).Outcome);
        Assert.Empty(_service.Asked);
    }

    [Fact]
    public void Killed_process_is_not_offered_for_resume()
    {
        _controller.Suspend(Key, ActionInitiator.User);
        _inspector.Alive = false;
        _controller.Kill(Key, ActionInitiator.User);

        Assert.Empty(_suspended.Items);
    }

    [Fact]
    public void Service_closes_the_branches_that_were_left()
    {
        _own.Tree = new TreeResult(ActionResult.Done,
        [
            new TreeResultItem(Child, "admin.exe", ActionResult.AccessDenied),
            new TreeResultItem(Other, "svc.exe", ActionResult.Refused(RefusalReason.Service)),
        ]);
        var grandchild = new TreeResultItem(new ProcessKey(503, 4), "deep.exe", ActionResult.Done);
        _service.Answer = request => new TreeResponse(request.Id, new TreeResult(ActionResult.Done, [grandchild]));

        var tree = _controller.KillTree(Key, ActionInitiator.User, confirmed: true);

        // Согласие человека было о корне, на ветку оно не переносится
        Assert.Equal([new KillTreeRequest(1, Child, Confirmed: false)], _service.Asked);
        Assert.Equal(
            [
                new TreeResultItem(Child, "admin.exe", ActionResult.Done),
                grandchild,
                new TreeResultItem(Other, "svc.exe", ActionResult.Refused(RefusalReason.Service)),
            ],
            tree.Items);
    }

    [Fact]
    public void Service_is_not_asked_about_the_speed()
    {
        // Канал такой команды не знает, а менять его без спроса нельзя
        Assert.Equal(ActionResult.AccessDenied, _controller.SetSpeed(Key, SpeedMode.Eco, ActionInitiator.User));
        Assert.Empty(_service.Asked);
    }

    [Fact]
    public void Console_window_that_went_after_the_branch_is_not_left()
    {
        // conhost пропадает сам, но только вслед за последней программой в своей консоли, а её закрыла служба
        _own.Tree = new TreeResult(ActionResult.Done,
        [
            new TreeResultItem(Other, "conhost.exe", ActionResult.NeedsConfirmation(RefusalReason.Shell)),
            new TreeResultItem(Child, "admin.exe", ActionResult.AccessDenied),
        ]);
        _service.Answer = request => new TreeResponse(request.Id, new TreeResult(ActionResult.Done, []));
        _inspector.LooksLeft[Other] = 2;

        Assert.Equal(
            [
                new TreeResultItem(Other, "conhost.exe", ActionResult.AlreadyExited),
                new TreeResultItem(Child, "admin.exe", ActionResult.Done),
            ],
            _controller.KillTree(Key, ActionInitiator.User).Items);
    }

    [Fact]
    public void Silent_service_is_asked_about_one_branch_only()
    {
        _own.Tree = new TreeResult(ActionResult.Done,
        [
            new TreeResultItem(Child, "a.exe", ActionResult.AccessDenied),
            new TreeResultItem(Other, "b.exe", ActionResult.AccessDenied),
        ]);
        _service.Answer = request => new ErrorResponse(request.Id, ServiceError.Unavailable);

        Assert.Equal(_own.Tree.Items, _controller.KillTree(Key, ActionInitiator.User).Items);
        Assert.Single(_service.Asked);
    }

    private sealed class FakeOwn : IProcessController
    {
        public ActionResult Answer { get; set; } = ActionResult.AccessDenied;

        public TreeResult Tree { get; set; } = new(ActionResult.AccessDenied, []);

        public ActionResult Kill(ProcessKey key, ActionInitiator by, bool confirmed = false) => Answer;

        public TreePlan PlanKillTree(ProcessKey root) => throw new NotSupportedException();

        public TreeResult KillTree(ProcessKey root, ActionInitiator by, bool confirmed = false) => Tree;

        public ActionResult Suspend(ProcessKey key, ActionInitiator by, bool confirmed = false) => Answer;

        public ActionResult Resume(ProcessKey key, ActionInitiator by) => Answer;

        public ActionResult SetPriority(ProcessKey key, ProcessPriority priority, ActionInitiator by, bool confirmed = false) => Answer;

        public ActionResult SetAffinity(ProcessKey key, ulong mask, ActionInitiator by, bool confirmed = false) => Answer;

        public ActionResult SetSpeed(ProcessKey key, SpeedMode mode, ActionInitiator by, bool confirmed = false) => Answer;
    }

    private sealed class FakeService : IServiceClient
    {
        public List<ServiceRequest> Asked { get; } = [];

        public Func<ServiceRequest, ServiceResponse> Answer { get; set; } = request => new ActionResponse(request.Id, ActionResult.Done);

        public Task<ServiceResponse> SendAsync(ServiceRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Task.FromResult(Answer(request));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeStore : ISuspendedProcessStore
    {
        public Dictionary<ProcessKey, SuspendedProcess> Items { get; } = [];

        public bool IsBroken { get; set; }

        public IReadOnlyList<SuspendedProcess> GetAll() => [.. Items.Values];

        public SuspendedProcess? Find(ProcessKey key) => Items.GetValueOrDefault(key);

        public bool TrySet(SuspendedProcess process)
        {
            if (!IsBroken)
                Items[process.Key] = process;
            return !IsBroken;
        }

        public void Remove(ProcessKey key) => Items.Remove(key);

        public void Prune(ProcessSnapshot snapshot) => throw new NotSupportedException();
    }

    private sealed class FakeInspector : IProcessInspector
    {
        public bool Alive { get; set; } = true;

        /// <summary>Сколько ещё раз процесс увидят, прежде чем он исчезнет.</summary>
        public Dictionary<ProcessKey, int> LooksLeft { get; } = [];

        public ProcessFacts? Inspect(ProcessKey key)
        {
            var isGone = LooksLeft.TryGetValue(key, out var looks) && looks == 0;
            if (looks > 0)
                LooksLeft[key] = looks - 1;
            return Alive && !isGone ? new ProcessFacts { Key = key, ImageName = "app.exe" } : null;
        }
    }
}
