using System.Text.Json;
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
    private readonly FakeVerifier _verifier = new();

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
        string? viewHash = "view-1", string? proof = null) =>
        new ApproveRequest(new ApprovalOperations([_operation]), _repository, _executor, _verifier, _events, _audit,
                new ApprovalsInstance(Instance), _time)
            .ExecuteAsync(approver, request.Id, version, paramsHash ?? request.ParamsHash, viewHash, proof, "10.0.0.1",
                CancellationToken.None);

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
    public async Task Somebody_else_does_not_reject(GlobalRole role, string code)
    {
        var request = Add();

        Assert.Equal(code, await Reject(Pwa(Guid.NewGuid(), role), request));
        AssertUntouched(request);
        Assert.Equal(ApprovalsAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task The_superadmin_rejects_a_foreign_request_as_an_emergency_stop()
    {
        var request = Add();
        var root = Guid.NewGuid();

        Assert.Null(await Reject(Pwa(root, GlobalRole.Superadmin), request));

        var transition = Assert.Single(_repository.Transitions);
        Assert.Equal((ApprovalStatus.Rejected, (bool?)true, (Guid?)root),
            (request.Status, (bool?)transition.DecidedBySuperadmin, (Guid?)transition.DecidedByUserId));
        Assert.Empty(_executor.Calls);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal(("approvals.request.rejected_by_superadmin", AuditOutcome.Succeeded), (entry.Action, entry.Outcome));
        Assert.Equal(
            new[] { $"approvalId={request.Id}", $"credential={request.RequesterCredentialId}", "operation=test.noop", $"owner={Ana}" },
            entry.Details!.Select(x => $"{x.Key}={x.Value}").Order());
        var decided = Assert.IsType<ApprovalDecided>(Assert.Single(_events.Published));
        Assert.Equal((request.Id, Ana, "Rejected", true), (decided.ApprovalId, decided.OwnerUserId, decided.Status, decided.DecidedBySuperadmin));
    }

    [Fact]
    public async Task The_superadmin_needs_the_version_to_reject_and_cannot_approve()
    {
        var request = Add();
        var root = Pwa(Guid.NewGuid(), GlobalRole.Superadmin);

        Assert.Equal(ApprovalErrorCodes.VersionRequired, await Reject(root, request, version: null));
        Assert.Equal(ApprovalErrorCodes.VersionMismatch, await Reject(root, request, version: 7));
        Assert.Equal(ApprovalErrorCodes.OwnerOnly, (await Approve(root, request)).Code);
        AssertUntouched(request);
    }

    [Fact]
    public async Task A_superadmin_who_owns_the_request_rejects_it_as_any_owner()
    {
        var request = Add();

        Assert.Null(await Reject(Pwa(Ana, GlobalRole.Superadmin), request));

        Assert.NotEqual(true, (bool?)Assert.Single(_repository.Transitions).DecidedBySuperadmin);
        Assert.Equal(ApprovalsAuditActions.RequestRejected, Assert.Single(_audit.Records).Action);
    }

    private Task<string?> Acknowledge(CurrentPrincipal principal, Guid id) =>
        new AcknowledgeApprovalNotice(_repository, _events, _audit, _time).ExecuteAsync(principal, id, "10.0.0.1", CancellationToken.None);

    [Fact]
    public async Task The_owner_acknowledges_the_notice_of_a_rejection()
    {
        var request = Add();
        await Reject(Pwa(Guid.NewGuid(), GlobalRole.Superadmin), request);
        _audit.Records.Clear();

        Assert.Null(await Acknowledge(Pwa(Ana), request.Id));

        Assert.Equal((request.Id, Now), Assert.Single(_repository.Acknowledged));
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task Only_the_owner_acknowledges(GlobalRole role)
    {
        var request = Add();

        Assert.Equal(ApprovalErrorCodes.NotFound, await Acknowledge(Pwa(Guid.NewGuid(), role), request.Id));
        Assert.Equal(ApprovalErrorCodes.NotFound, await Acknowledge(Pwa(Guid.NewGuid(), role), Guid.NewGuid()));

        Assert.Empty(_repository.Acknowledged);
        var entry = Assert.Single(_audit.Records);
        Assert.Equal((ApprovalsAuditActions.AccessDenied, AuditOutcome.Denied), (entry.Action, entry.Outcome));
    }

    [Fact]
    public async Task Only_a_web_session_acknowledges()
    {
        var request = Add();

        Assert.Equal(ApprovalErrorCodes.InteractiveSessionRequired,
            await Acknowledge(Pwa(Ana) with { SessionKind = SessionKind.OAuthClient }, request.Id));
        Assert.Empty(_repository.Acknowledged);
    }

    private sealed class FakeExecutor : IApprovalExecutor
    {
        public List<(ApprovalRequest, CurrentPrincipal)> Calls { get; } = [];

        public Task<ApprovalOutcome> ExecuteAsync(ApprovalRequest request, CurrentPrincipal approver, JsonElement? shown, CancellationToken ct)
        {
            Assert.False(ct.CanBeCanceled);
            Calls.Add((request, approver));
            return Task.FromResult(new ApprovalOutcome(ApprovalStatus.Succeeded));
        }
    }

    // Issue 0304: the password again (approvals.md section 6.2, step 4 bis).

    private ApprovalRequest AddSensitive(string operation = "test.noop", bool declared = true)
    {
        _operation.Operation = operation;
        _operation.RequiresReauthentication = declared;
        var request = ApprovalRequest.Create(new NewApprovalRequest(Ana, RequesterKind.Token, Guid.NewGuid(), "Asistente", operation,
            ApprovalFixtures.Json("""{"a":1}"""), ApprovalFixtures.Json($$"""[{"id":"{{NoopOperation.Node}}","version":1}]"""),
            [NoopOperation.Node], "Operación de prueba"), TimeSpan.FromHours(1), Now);
        _repository.Items.Add(request);
        return request;
    }

    [Fact]
    public async Task A_sensitive_operation_consumes_the_proof_and_records_it()
    {
        var request = AddSensitive();

        var result = await Approve(Pwa(Ana), request, proof: "proof-1");

        Assert.Null(result.Code);
        Assert.Equal((Ana, "approval", request.Id, "proof-1"), Assert.Single(_verifier.Consumed));
        Assert.True(request.Reauthenticated);
        Assert.Equal("true", Assert.Single(_audit.Records).Details!["reauthenticated"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Without_a_proof_it_stays_pending(string? proof)
    {
        var request = AddSensitive();

        var result = await Approve(Pwa(Ana), request, proof: proof);

        Assert.Equal("reauthentication_required", result.Code);
        Assert.Empty(_verifier.Consumed);
        AssertUntouched(request);
    }

    [Theory]
    [InlineData(ReauthenticationFailure.Unknown, "unknown")]
    [InlineData(ReauthenticationFailure.Expired, "expired")]
    [InlineData(ReauthenticationFailure.Consumed, "consumed")]
    [InlineData(ReauthenticationFailure.OtherSession, "other_session")]
    [InlineData(ReauthenticationFailure.OtherTarget, "other_target")]
    public async Task A_proof_that_is_not_accepted_says_why(ReauthenticationFailure failure, string reason)
    {
        var request = AddSensitive();
        _verifier.Answer = ReauthenticationCheck.Invalid(failure);

        var result = await Approve(Pwa(Ana), request, proof: "proof-1");

        Assert.Equal(("reauthentication_invalid", reason), (result.Code, result.Reason));
        AssertUntouched(request);
    }

    [Theory]
    [InlineData("authorization.set_ace")]
    [InlineData("authorization.remove_ace")]
    [InlineData("identity.issue_token")]
    [InlineData("identity.manage_user")]
    [InlineData("replication.configure")]
    [InlineData("backup.create_job")]
    [InlineData("backup.update_job")]
    public async Task A_name_of_the_closed_list_asks_for_it_even_if_the_operation_forgets(string operation)
    {
        var request = AddSensitive(operation, declared: false);

        var result = await Approve(Pwa(Ana), request);

        Assert.Equal("reauthentication_required", result.Code);
        AssertUntouched(request);
    }

    [Theory]
    [InlineData("storage.trash_node")]
    [InlineData("backup.delete_job")]
    [InlineData("backup.cancel_run")]
    public async Task The_others_ignore_the_proof(string operation)
    {
        var request = AddSensitive(operation, declared: false);

        var result = await Approve(Pwa(Ana), request, proof: "proof-1");

        Assert.Null(result.Code);
        Assert.Empty(_verifier.Consumed);
        Assert.False(request.Reauthenticated);
    }

    [Fact]
    public async Task The_proof_is_not_spent_when_an_earlier_check_fails_and_rejecting_never_asks_for_it()
    {
        var request = AddSensitive();
        var ana = Pwa(Ana);

        Assert.Equal(ApprovalErrorCodes.ParamsMismatch, (await Approve(ana, request, paramsHash: "x", proof: "p")).Code);
        Assert.Equal(ApprovalErrorCodes.Stale, (await Approve(ana, request, viewHash: "old", proof: "p")).Code);
        Assert.Equal(ApprovalErrorCodes.VersionMismatch, (await Approve(ana, request, version: 7, proof: "p")).Code);
        Assert.Null(await Reject(ana, request));
        Assert.Empty(_verifier.Consumed);
    }

    [Fact]
    public async Task The_proof_is_spent_even_if_the_approval_fails_afterwards()
    {
        var request = AddSensitive();
        // It expires between the first checks and the transition.
        _operation.Describing = () => _time.Now = Now.AddHours(2);

        var result = await Approve(Pwa(Ana), request, proof: "proof-1");

        Assert.Equal(ApprovalErrorCodes.Expired, result.Code);
        Assert.Single(_verifier.Consumed);
        Assert.Empty(_executor.Calls);
    }

}
