using System.Text.Json;
using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

public sealed class ExecutionTests : IExecutionLog
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeApprovalsSettings _settings = new();
    private readonly AuditContext _context = new();
    private readonly ApprovalsInstance _instance = new(Guid.NewGuid());
    private readonly List<string> _calls = [];
    private readonly List<string> _log = [];
    private readonly ScriptedOperation _operation;
    private readonly FakeQueries _identity;

    public ExecutionTests()
    {
        _operation = new ScriptedOperation(_calls);
        _identity = new FakeQueries(_calls);
    }

    void IExecutionLog.Warn(Guid approvalId, string operation, string problem, string? errorType) => _log.Add($"{problem} {errorType}");

    private static CurrentPrincipal Approver() =>
        new(PrincipalType.User, Ana, Ana, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private async Task<(ApprovalRequest Request, ApprovalOutcome Outcome)> RunAsync(
        TimeProvider? executionClock = null, TimeProvider? waitClock = null)
    {
        var request = ApprovalRequest.Create(new NewApprovalRequest(Ana, RequesterKind.Token, Guid.NewGuid(), "Asistente", "test.noop",
            ApprovalFixtures.Json("""{"a":1}"""), ApprovalFixtures.Json(ScriptedOperation.Fingerprint(1)), [NoopOperation.Node], "Prueba"),
            TimeSpan.FromHours(1), Now);
        var approver = Approver();
        request.Approve(Ana, approver.SessionId!.Value, _instance.Id, reauthenticated: false, Now);
        _repository.Items.Add(request);
        // A copy, as ApproveRequest holds: the stored one only changes through the repository.
        request = (await _repository.GetAsync(request.Id, CancellationToken.None))!;
        var executor = new ApprovalExecutor(new ApprovalOperations([_operation]), _repository, _identity, _settings, _audit, _context,
            _events, this, _instance, executionClock ?? new FakeTime(Now));
        var outcome = await new DetachedApprovalExecutor(new Scopes(this, executor), _settings, this, new RunningExecutions(), waitClock ?? new FakeTime(Now))
            .ExecuteAsync(request, approver, null, new CancellationToken(canceled: true))
            .WaitAsync(TimeSpan.FromSeconds(30));
        return (_repository.Items.Single(), outcome);
    }

    private void AssertFailed(ApprovalRequest stored, ApprovalOutcome outcome, string code)
    {
        Assert.Equal((ApprovalStatus.Failed, code), (outcome.Status, outcome.FailureCode));
        Assert.Equal((ApprovalStatus.Failed, code), (stored.Status, stored.FailureCode));
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.RequestFailed, AuditOutcome.Failed, code), (entry.Action, entry.Outcome, entry.Details["reason"]));
    }

    [Fact]
    public async Task Runs_the_checks_in_order_and_keeps_the_public_result_only()
    {
        var (stored, outcome) = await RunAsync();

        Assert.Equal(["credential", "prepare", "fingerprint", "withheld", "execute"], _calls);
        Assert.Equal(ApprovalStatus.Succeeded, outcome.Status);
        Assert.Equal("""{"secret":"s3"}""", outcome.ShownOnce?.GetRawText());
        Assert.Equal((ApprovalStatus.Succeeded, """{"id":"x"}"""), (stored.Status, stored.ResultJson));
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.RequestExecuted, AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.DoesNotContain("s3", string.Join(' ', entry.Details.Values));
        var decided = Assert.IsType<ApprovalDecided>(Assert.Single(_events.Published));
        Assert.Equal("Succeeded", decided.Status);
    }

    [Fact]
    public async Task The_operation_runs_inside_the_audit_context_which_ends_with_it()
    {
        var store = new List<IReadOnlyDictionary<string, string>>();
        _operation.Body = async ct =>
        {
            var probe = new FakeContextProbe(_context);
            store.Add(await probe.DetailsAsync());
            return new ApprovalExecution.Succeeded(ApprovalFixtures.Json("{}"));
        };

        var (request, _) = await RunAsync();

        var details = Assert.Single(store);
        Assert.Equal(request.Id.ToString(), details.GetValueOrDefault(AuditContextKeys.ApprovalId));
        Assert.Equal("test.noop", details.GetValueOrDefault(AuditContextKeys.ApprovalOperation));
        Assert.Equal(request.RequesterCredentialId.ToString(), details.GetValueOrDefault(AuditContextKeys.RequesterId));
        Assert.Empty(await new FakeContextProbe(_context).DetailsAsync());
    }

    [Fact]
    public async Task A_revoked_credential_stops_before_preparing()
    {
        _identity.Revoked = true;

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, ApprovalErrorCodes.RequesterRevoked);
        Assert.Equal(["credential"], _calls);
    }

    [Theory]
    [InlineData("out_of_requester_scope")]
    [InlineData("node_action_denied")]
    [InlineData("scope_exceeds_requester")]
    public async Task A_rejected_preparation_fails_with_its_code(string code)
    {
        _operation.RejectWith = code;

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, code);
        Assert.Equal(["credential", "prepare"], _calls);
    }

    [Fact]
    public async Task Changed_targets_are_not_executed()
    {
        _operation.TargetVersion = 2;

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, "approval_target_changed");
        Assert.DoesNotContain("execute", _calls);
    }

    [Theory]
    [InlineData("principal_not_found")]
    [InlineData("user_not_found")]
    public async Task A_failure_that_reveals_the_directory_is_redacted_in_the_result(string code)
    {
        _operation.Body = _ => Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed(code));

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, code);
        Assert.Equal("""{"failureCode":"execution_failed"}""", stored.ResultJson);
    }

    [Theory]
    [InlineData(true, """{"failureCode":"execution_failed"}""")]
    [InlineData(false, """{"failureCode":"username_taken","why":"taken"}""")]
    public async Task An_operation_says_whether_the_requester_may_learn_its_failure(bool hidden, string result)
    {
        _operation.Body = _ => Task.FromResult<ApprovalExecution>(
            new ApprovalExecution.Failed("username_taken", ApprovalFixtures.Json("""{"why":"taken"}""")) { HiddenFromRequester = hidden });

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, "username_taken");
        Assert.Equal(result, stored.ResultJson);
    }

    [Theory]
    [InlineData(true, """{"failureCode":"execution_failed"}""")]
    [InlineData(false, """{"failureCode":"approval_target_changed"}""")]
    public async Task Changed_targets_are_hidden_from_the_requester_if_the_operation_says_so(bool hides, string result)
    {
        _operation.TargetVersion = 2;
        _operation.HidesTargetChange = hides;

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, "approval_target_changed");
        Assert.Equal(result, stored.ResultJson);
    }

    [Theory]
    [InlineData(false, """{"id":"x","nodeCount":3,"withheldFromRequester":["nodeCount"]}""")]
    [InlineData(true, """{"failureCode":"purge_in_progress","nodeCount":3,"withheldFromRequester":["nodeCount"]}""")]
    public async Task What_the_requester_may_not_receive_is_marked_in_the_result(bool fails, string result)
    {
        _operation.Withheld = ["nodeCount"];
        _operation.Body = _ => Task.FromResult<ApprovalExecution>(fails
            ? new ApprovalExecution.Failed("purge_in_progress", ApprovalFixtures.Json("""{"nodeCount":3}"""))
            : new ApprovalExecution.Succeeded(ApprovalFixtures.Json("""{"id":"x","nodeCount":3}""")));

        var (stored, outcome) = await RunAsync();

        Assert.Equal(result, stored.ResultJson);
        // The approver keeps the totals.
        Assert.Equal(3, outcome.Result!.Value.GetProperty("nodeCount").GetInt32());
        Assert.False(outcome.Result!.Value.TryGetProperty("withheldFromRequester", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_exception_of_the_operation_is_execution_failed(bool cancellation)
    {
        _operation.Body = _ => throw (cancellation ? new OperationCanceledException() : new InvalidOperationException("s3"));

        var (stored, outcome) = await RunAsync();

        AssertFailed(stored, outcome, "execution_failed");
        Assert.DoesNotContain("s3", string.Join(' ', _log));
    }

    [Fact]
    public async Task Only_the_execution_timeout_cuts_the_operation()
    {
        // The timeout runs out when the operation has started; the margin of the caller never does.
        var executionClock = new ManualTimers(Now);
        _operation.Body = async ct =>
        {
            executionClock.Elapse();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new ApprovalExecution.Succeeded(ApprovalFixtures.Json("{}"));
        };

        var (stored, outcome) = await RunAsync(executionClock, new ManualTimers(Now));

        AssertFailed(stored, outcome, "timeout");
    }

    [Fact]
    public async Task An_operation_that_ignores_the_cancellation_is_left_executing()
    {
        _settings.Current = new() { ExecutionTimeout = TimeSpan.FromMilliseconds(100) };
        var never = new TaskCompletionSource<ApprovalExecution>();
        _operation.Body = _ => never.Task;

        var (stored, outcome) = await RunAsync();

        Assert.Equal((ApprovalStatus.Executing, null), (outcome.Status, outcome.FailureCode));
        Assert.Equal(ApprovalStatus.Executing, stored.Status);
        Assert.Empty(_audit.Records);
        Assert.Single(_log);
    }

    [Fact]
    public async Task A_result_that_arrives_late_is_recorded_from_its_own_scope()
    {
        _settings.Current = new() { ExecutionTimeout = TimeSpan.FromMilliseconds(100) };
        var late = new TaskCompletionSource<ApprovalExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
        _operation.Body = _ => late.Task;
        var (_, outcome) = await RunAsync();
        Assert.Equal(ApprovalStatus.Executing, outcome.Status);
        Assert.False(_scopeClosed.Task.IsCompleted);

        late.SetResult(new ApprovalExecution.Succeeded(ApprovalFixtures.Json("""{"id":"x"}"""),
            ApprovalFixtures.Json("""{"secret":"s3"}""")));
        await _scopeClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ApprovalStatus.Succeeded, _repository.Items.Single().Status);
        Assert.Equal(ApprovalsAuditActions.RequestExecuted, Assert.Single(_audit.Records).Action);
        Assert.IsType<ApprovalDecided>(Assert.Single(_events.Published));
    }

    [Fact]
    public async Task A_shutdown_waits_for_the_executions_that_are_still_running()
    {
        var running = new RunningExecutions();
        var execution = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        running.Track(execution.Task);

        var drain = running.DrainAsync(CancellationToken.None);
        Assert.False(drain.IsCompleted);
        using var gaveUp = new CancellationTokenSource();
        var bounded = running.DrainAsync(gaveUp.Token);
        await gaveUp.CancelAsync();
        await bounded.WaitAsync(TimeSpan.FromSeconds(5));

        execution.SetResult();
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_closing_that_was_saved_although_it_threw_is_announced()
    {
        _repository.SavesThatThrowAfterwards = 1;

        var (stored, outcome) = await RunAsync();

        Assert.Equal((ApprovalStatus.Succeeded, ApprovalStatus.Succeeded), (outcome.Status, stored.Status));
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task A_publisher_that_throws_does_not_lose_the_shown_once_result()
    {
        _events.Failure = new InvalidOperationException("A handler cannot be built.");

        var (_, outcome) = await RunAsync();

        Assert.Equal("""{"secret":"s3"}""", outcome.ShownOnce?.GetRawText());
    }

    [Fact]
    public async Task The_operation_may_keep_the_parameters_it_receives()
    {
        await RunAsync();

        Assert.Equal("""{"a":1}""", _operation.Received!.Value.GetRawText());
    }

    [Fact]
    public async Task A_result_that_cannot_be_stored_still_succeeded()
    {
        _operation.Body = _ => Task.FromResult<ApprovalExecution>(
            new ApprovalExecution.Succeeded(ApprovalFixtures.Json("""{"s3":1,"s3":2}""")));

        var (stored, outcome) = await RunAsync();

        Assert.Equal(ApprovalStatus.Succeeded, outcome.Status);
        Assert.Equal((ApprovalStatus.Succeeded, """{"unavailable":"result_not_storable"}"""), (stored.Status, stored.ResultJson));
        Assert.DoesNotContain("s3", string.Join(' ', Assert.Single(_log)));
    }

    [Fact]
    public async Task The_closing_is_retried()
    {
        _repository.FailingSaves = 2;

        var (stored, outcome) = await RunAsync();

        Assert.Equal((ApprovalStatus.Succeeded, ApprovalStatus.Succeeded), (outcome.Status, stored.Status));
    }

    [Theory]
    [InlineData(true, ApprovalStatus.Succeeded)]
    [InlineData(false, ApprovalStatus.Executing)]
    public async Task A_closing_that_cannot_be_stored_never_answers_failed(bool succeeds, ApprovalStatus answered)
    {
        _repository.FailingSaves = 100;
        if (!succeeds) _operation.Body = _ => Task.FromResult<ApprovalExecution>(new ApprovalExecution.Failed("node_action_denied"));

        var (stored, outcome) = await RunAsync();

        Assert.Equal((answered, null), (outcome.Status, outcome.FailureCode));
        Assert.Equal(ApprovalStatus.Executing, stored.Status);
        Assert.Empty(_events.Published);
    }

    /// <summary>What another module writes during the execution, through the real <see cref="AuditLog"/>.</summary>
    private sealed class FakeContextProbe(AuditContext context) : global::DeviceCloud.Audit.Application.Ports.IAuditEntryStore
    {
        private IReadOnlyDictionary<string, string> _details = new Dictionary<string, string>();

        public Task AppendAsync(global::DeviceCloud.Audit.Domain.AuditEntry entry, CancellationToken ct)
        {
            using var json = JsonDocument.Parse(entry.DetailsJson);
            _details = json.RootElement.GetProperty("data").Deserialize<Dictionary<string, string>>()!;
            return Task.CompletedTask;
        }

        public async Task<IReadOnlyDictionary<string, string>> DetailsAsync()
        {
            await new AuditLog(this, context: context).RecordAsync(new AuditRecord(Now, AuditPrincipal.User(Ana), "storage.node.moved",
                AuditOutcome.Succeeded, null, null, new Dictionary<string, string>(), null), CancellationToken.None);
            return _details;
        }
    }

    private readonly TaskCompletionSource _scopeClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Scopes(ExecutionTests test, ApprovalExecutor executor) : IApprovalExecutionScopes
    {
        public IApprovalExecutionScope Create() => new Scope(test, executor);

        private sealed class Scope(ExecutionTests test, ApprovalExecutor executor) : IApprovalExecutionScope
        {
            public ApprovalExecutor Executor => executor;

            public ValueTask DisposeAsync()
            {
                test._scopeClosed.TrySetResult();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class ScriptedOperation(List<string> calls) : IApprovalOperation
    {
        public string Operation => "test.noop";
        public ApprovalOperationKind Kind => ApprovalOperationKind.ApprovalOnly;
        public string? RejectWith { get; set; }
        public int TargetVersion { get; set; } = 1;
        public bool HidesTargetChange { get; set; }
        public JsonElement? Received { get; private set; }

        public Func<CancellationToken, Task<ApprovalExecution>> Body { get; set; } = _ => Task.FromResult<ApprovalExecution>(
            new ApprovalExecution.Succeeded(ApprovalFixtures.Json("""{"id":"x"}"""), ApprovalFixtures.Json("""{"secret":"s3"}""")));

        public static string Fingerprint(int version) => $$"""[{"id":"{{NoopOperation.Node}}","version":{{version}}}]""";

        public Task<ApprovalPreparation> PrepareAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
        {
            calls.Add("prepare");
            return Task.FromResult<ApprovalPreparation>(RejectWith is { } code
                ? new ApprovalPreparation.Rejected(code)
                : new ApprovalPreparation.Ok([NoopOperation.Node], ApprovalFixtures.Json(Fingerprint(1)), "Prueba"));
        }

        public IReadOnlyList<string> Withheld { get; set; } = [];

        public Task<IReadOnlyList<string>> WithheldFromRequesterAsync(CurrentPrincipal requester, JsonElement parameters, CancellationToken ct)
        {
            calls.Add("withheld");
            return Task.FromResult(Withheld);
        }

        public Task<ApprovalView> DescribeAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JsonElement> FingerprintAsync(JsonElement parameters, CancellationToken ct)
        {
            calls.Add("fingerprint");
            return Task.FromResult(ApprovalFixtures.Json(Fingerprint(TargetVersion)));
        }

        public Task<ApprovalExecution> ExecuteAsync(CurrentPrincipal approver, JsonElement parameters, CancellationToken ct)
        {
            Received = parameters;
            calls.Add("execute");
            return Body(ct);
        }
    }

    private sealed class FakeQueries(List<string> calls) : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public bool Revoked { get; set; }

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct)
        {
            calls.Add("credential");
            return Task.FromResult(Revoked ? null : new CurrentPrincipal(PrincipalType.Token, credential.Id, Ana, GlobalRole.User,
                null, null, null));
        }

        public Task<IdentityUserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsUserActiveAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSessionActiveAsync(Guid sessionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetDeviceOwnerAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IdentityDeviceSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityUserSummary>> ListUsersAsync(IdentityUserFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListActiveDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityDeviceSummary>> ListAllDevicesAsync(int skip, int take, CancellationToken ct) => throw new NotSupportedException();
    }
}
