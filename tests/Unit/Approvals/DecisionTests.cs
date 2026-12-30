using DeviceCloud.Approvals.Application;
using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0272: the decision of a request (approvals.md section 6.2, steps 1 to 5).</summary>
public sealed class DecisionTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 10, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Ana = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Instance = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeTime _time = new(Now);
    private readonly NoopOperation _operation = new();
    private readonly FakeExecutor _executor = new();

    private static CurrentPrincipal Pwa(Guid user, GlobalRole role = GlobalRole.User) =>
        new(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.Pwa);

    private ApprovalRequest Add()
    {
        var request = ApprovalRequest.Create(new NewApprovalRequest(Ana, RequesterKind.Token, Guid.NewGuid(), "Asistente", "test.noop",
            ApprovalFixtures.Json("""{"a":1}"""), ApprovalFixtures.Json($$"""[{"id":"{{NoopOperation.Node}}","version":1}]"""),
            [NoopOperation.Node], "Operación de prueba"), TimeSpan.FromHours(1), Now);
        _repository.Items.Add(request);
        return request;
    }

    private Task<ApproveResult> Approve(CurrentPrincipal approver, ApprovalRequest request, int? version = 1, string? paramsHash = null,
        string? viewHash = "view-1", bool executor = true) =>
        new ApproveRequest(new ApprovalOperations([_operation]), _repository, executor ? [_executor] : [], _events, _audit,
                new ApprovalsInstance(Instance), _time)
            .ExecuteAsync(approver, request.Id, version, paramsHash ?? request.ParamsHash, viewHash, "10.0.0.1", CancellationToken.None);

    private Task<string?> Reject(CurrentPrincipal approver, ApprovalRequest request, int? version = 1) =>
        new RejectRequest(_repository, _events, _audit, _time).ExecuteAsync(approver, request.Id, version, "10.0.0.1", CancellationToken.None);

    private void AssertUntouched(ApprovalRequest request)
    {
        Assert.Equal(ApprovalStatus.Pending, request.Status);
        Assert.Equal(1, request.Version);
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task The_owner_approves_and_the_executor_runs_it_once_with_that_principal()
    {
        var request = Add();
        var ana = Pwa(Ana);

        var result = await Approve(ana, request);

        Assert.Null(result.Code);
        Assert.Equal(ApprovalStatus.Succeeded, result.Outcome?.Status);
        var (run, approver) = Assert.Single(_executor.Calls);
        Assert.Same(ana, approver);
        Assert.Equal(ApprovalStatus.Executing, run.Status);
        Assert.Equal(Instance, run.ExecutingInstanceId);
        Assert.Equal(ApprovalStatus.Executing, request.Status);
        Assert.Same(ana, Assert.Single(_operation.DescribedBy));
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.RequestApproved, AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.Equal(AuditPrincipal.User(Ana), entry.Principal);
        Assert.Equal(request.Id, entry.TargetId);
    }

    [Theory]
    [InlineData(GlobalRole.User, ApprovalErrorCodes.NotFound)]
    [InlineData(GlobalRole.Admin, ApprovalErrorCodes.NotFound)]
    [InlineData(GlobalRole.Superadmin, ApprovalErrorCodes.OwnerOnly)]
    public async Task Somebody_else_never_approves(GlobalRole role, string code)
    {
        var request = Add();

        var result = await Approve(Pwa(Guid.NewGuid(), role), request);

        Assert.Equal(code, result.Code);
        AssertUntouched(request);
        Assert.Empty(_operation.DescribedBy);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.AccessDenied, AuditOutcome.Denied), (entry.Action, entry.Outcome));
    }

    [Theory]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    [InlineData(PrincipalType.User, SessionKind.Device)]
    [InlineData(PrincipalType.Token, null)]
    public async Task Only_a_Pwa_session_decides(PrincipalType type, SessionKind? kind)
    {
        var request = Add();
        var caller = new CurrentPrincipal(type, Ana, Ana, GlobalRole.User, null, Guid.NewGuid(), kind);

        var approve = await Approve(caller, request);
        var reject = await Reject(caller, request);

        Assert.Equal(ApprovalErrorCodes.InteractiveSessionRequired, approve.Code);
        Assert.Equal(ApprovalErrorCodes.InteractiveSessionRequired, reject);
        AssertUntouched(request);
    }

    [Theory]
    [InlineData(null, ApprovalErrorCodes.VersionRequired)]
    [InlineData(0, ApprovalErrorCodes.VersionMismatch)]
    public async Task The_version_is_required_and_must_match(int? version, string code)
    {
        var request = Add();

        Assert.Equal(code, (await Approve(Pwa(Ana), request, version)).Code);
        Assert.Equal(code, await Reject(Pwa(Ana), request, version));
        AssertUntouched(request);
    }

    [Fact]
    public async Task Other_parameters_than_the_seen_ones_are_refused()
    {
        var request = Add();

        var result = await Approve(Pwa(Ana), request, paramsHash: new string('0', 64));

        Assert.Equal(ApprovalErrorCodes.ParamsMismatch, result.Code);
        AssertUntouched(request);
    }

    [Fact]
    public async Task A_stale_view_returns_the_new_one_and_keeps_the_request_pending()
    {
        var request = Add();
        _operation.ViewHash = "view-2";

        var result = await Approve(Pwa(Ana), request);

        Assert.Equal(ApprovalErrorCodes.Stale, result.Code);
        Assert.Equal("view-2", result.View?.ViewHash);
        AssertUntouched(request);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task At_the_expiry_instant_it_expires_and_nothing_runs(bool approve)
    {
        var request = Add();
        _time.Now = request.ExpiresAt;

        var code = approve ? (await Approve(Pwa(Ana), request)).Code : await Reject(Pwa(Ana), request);

        Assert.Equal(ApprovalErrorCodes.Expired, code);
        Assert.Equal(ApprovalStatus.Expired, request.Status);
        Assert.Empty(_executor.Calls);
        Assert.IsType<ApprovalExpired>(Assert.Single(_events.Published));
    }

    [Theory]
    [InlineData(ApprovalStatus.Executing, ApprovalErrorCodes.NotPending)]
    [InlineData(ApprovalStatus.Rejected, ApprovalErrorCodes.NotPending)]
    [InlineData(ApprovalStatus.Expired, ApprovalErrorCodes.Expired)]
    public async Task A_change_between_the_checks_and_the_update_is_read_again(ApprovalStatus winner, string code)
    {
        var request = Add();
        _repository.BeforeTransition = () =>
        {
            FakeApprovalRepository.Set(request, nameof(ApprovalRequest.Status), winner);
            FakeApprovalRepository.Set(request, nameof(ApprovalRequest.Version), 2);
        };

        var result = await Approve(Pwa(Ana), request);

        Assert.Equal(code, result.Code);
        Assert.Empty(_executor.Calls);
    }

    [Fact]
    public async Task Without_an_executor_nothing_is_approved()
    {
        var request = Add();

        var result = await Approve(Pwa(Ana), request, executor: false);

        Assert.True(result.Unavailable);
        AssertUntouched(request);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task The_owner_rejects_and_nothing_runs()
    {
        var request = Add();

        var code = await Reject(Pwa(Ana), request);

        Assert.Null(code);
        Assert.Equal(ApprovalStatus.Rejected, request.Status);
        Assert.Empty(_executor.Calls);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.RequestRejected, AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        var decided = Assert.IsType<ApprovalDecided>(Assert.Single(_events.Published));
        Assert.Equal((request.Id, Ana, "Rejected", false), (decided.ApprovalId, decided.OwnerUserId, decided.Status, decided.DecidedBySuperadmin));
    }

    [Theory]
    [InlineData(GlobalRole.Admin, ApprovalErrorCodes.NotFound)]
    [InlineData(GlobalRole.Superadmin, ApprovalErrorCodes.OwnerOnly)] // until issue 0305 lets the superadmin reject
    public async Task Somebody_else_does_not_reject(GlobalRole role, string code)
    {
        var request = Add();

        Assert.Equal(code, await Reject(Pwa(Guid.NewGuid(), role), request));
        AssertUntouched(request);
        Assert.Equal(ApprovalsAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    private sealed class FakeExecutor : IApprovalExecutor
    {
        public List<(ApprovalRequest, CurrentPrincipal)> Calls { get; } = [];

        public Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, CancellationToken ct)
        {
            Assert.False(ct.CanBeCanceled);
            Calls.Add((request, approver));
            return Task.FromResult(new ApprovalOutcome(ApprovalStatus.Succeeded));
        }
    }
}
