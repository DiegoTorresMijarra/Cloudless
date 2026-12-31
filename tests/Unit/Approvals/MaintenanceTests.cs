using DeviceCloud.Approvals.Application.Ports;
using DeviceCloud.Approvals.Application.Requests;
using DeviceCloud.Approvals.Contracts;
using DeviceCloud.Approvals.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using Xunit;
using static DeviceCloud.Unit.Tests.Approvals.ApprovalFixtures;

namespace DeviceCloud.Unit.Tests.Approvals;

/// <summary>Issue 0274: the periodic jobs and the event handlers (approvals.md 6.5).</summary>
public class MaintenanceTests
{
    private static readonly Guid OtherCredential = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid OtherInstance = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private readonly FakeApprovalRepository _repository = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeEvents _events = new();
    private readonly FakeTime _time = new(Ten);
    private readonly FakeApprovalsSettings _settings = new();
    private readonly FakeIdentity _identity = new();
    private readonly FakeNonces _nonces = new();

    private ExpireApprovals Expire => new(_repository, _audit, _events, _time);

    private MarkInterruptedApprovals Interrupt =>
        new(_repository, new ApprovalsInstance(Instance), _settings, _audit, _events, _time);

    private CancelPendingRequests Cancel => new(_repository, _audit, _time);

    private CancelApprovalsOfInactiveCredentials Reconcile => new(_repository, _identity, Cancel);

    private RevokedRequesterHandlers Handlers => new(Cancel);

    private ApprovalRequest Add(Guid? credential = null, Guid? owner = null, DateTimeOffset? createdAt = null,
        RequesterKind kind = RequesterKind.Token, string? clientId = null)
    {
        var draft = Draft($$"""{"n":{{_repository.Items.Count}}}""") with
        {
            OwnerUserId = owner ?? Owner,
            RequesterCredentialId = credential ?? Credential,
            RequesterKind = kind,
            ClientId = clientId,
        };
        var request = ApprovalRequest.Create(draft, Lifetime, createdAt ?? Ten);
        _repository.Items.Add(request);
        return request;
    }

    private ApprovalRequest Executing(Guid instance, DateTimeOffset since)
    {
        var request = Add(createdAt: since);
        request.Approve(Owner, Session, instance, false, since);
        return request;
    }

    private AuditRecord SingleAudit(string action, int count)
    {
        var record = Assert.Single(_audit.Records);
        Assert.Equal((action, AuditOutcome.Succeeded, AuditPrincipal.System), (record.Action, record.Outcome, record.Principal));
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), record.Details["count"]);
        return record;
    }

    private void Forget()
    {
        _audit.Records.Clear();
        _events.Published.Clear();
    }

    [Fact]
    public async Task Due_requests_expire_with_an_event_each_and_one_audit_entry_for_the_pass()
    {
        var due = new[] { Add(createdAt: Ten.AddHours(-2)), Add(createdAt: Ten.AddHours(-3)), Add(createdAt: Ten.AddHours(-1)) };
        var live = Add();

        var expired = await Expire.RunAsync(CancellationToken.None);

        Assert.Equal(3, expired);
        Assert.All(due, x => Assert.Equal(ApprovalStatus.Expired, x.Status));
        Assert.Equal(ApprovalStatus.Pending, live.Status);
        Assert.Equal(due.Select(x => x.Id).Order(), _events.Published.Cast<ApprovalExpired>().Select(x => x.ApprovalId).Order());
        SingleAudit("approvals.request.expired", 3);

        Forget();
        Assert.Equal(0, await Expire.RunAsync(CancellationToken.None));
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_pass_takes_every_batch()
    {
        for (var i = 0; i < 250; i++)
            Add(createdAt: Ten.AddHours(-2));

        Assert.Equal(250, await Expire.RunAsync(CancellationToken.None));

        SingleAudit("approvals.request.expired", 250);
        Assert.Equal(250, _events.Published.Count);
    }

    [Fact]
    public async Task An_execution_of_any_instance_is_interrupted_only_after_the_limit()
    {
        var old = Executing(Instance, Ten.AddMinutes(-11));
        var recent = Executing(Instance, Ten.AddMinutes(-9));
        var foreign = Executing(OtherInstance, Ten.AddMinutes(-30));

        Assert.Equal(2, await Interrupt.RunAsync(CancellationToken.None));

        Assert.Equal(ApprovalStatus.Interrupted, old.Status);
        Assert.Equal(ApprovalStatus.Executing, recent.Status);
        Assert.Equal(ApprovalStatus.Interrupted, foreign.Status);
        Assert.Equal(new[] { old.Id, foreign.Id }.Order(), _events.Published.Cast<ApprovalDecided>().Select(x => x.ApprovalId).Order());
        Assert.All(_events.Published.Cast<ApprovalDecided>(),
            x => Assert.Equal((Owner, "Interrupted", false), (x.OwnerUserId, x.Status, x.DecidedBySuperadmin)));
        SingleAudit("approvals.request.interrupted", 2);

        Forget();
        Assert.Equal(0, await Interrupt.RunAsync(CancellationToken.None));
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task At_startup_the_executions_of_other_instances_are_interrupted_without_waiting()
    {
        var foreign = Executing(OtherInstance, Ten.AddMinutes(-1));
        var own = Executing(Instance, Ten.AddMinutes(-30));

        Assert.Equal(1, await Interrupt.RunAtStartupAsync(CancellationToken.None));

        Assert.Equal(ApprovalStatus.Interrupted, foreign.Status);
        Assert.Equal(ApprovalStatus.Executing, own.Status);
        SingleAudit("approvals.request.interrupted", 1);
    }

    [Fact]
    public async Task The_reconciliation_cancels_the_requests_of_the_credentials_that_are_not_valid()
    {
        var grant = Guid.Parse("88888888-8888-8888-8888-888888888888");
        var lost = new[] { Add(), Add(), Add(grant, kind: RequesterKind.ClientGrant, clientId: "c1") };
        var valid = Add(OtherCredential);
        var executing = Executing(Instance, Ten);
        _identity.Invalid.Add(AiCredentialRef.Token(Credential));
        _identity.Invalid.Add(AiCredentialRef.ClientGrant(grant));

        var result = await Reconcile.RunAsync(CancellationToken.None);

        Assert.Equal(3, result.Cancelled);
        Assert.Empty(result.Failures);
        Assert.All(lost, x => Assert.Equal((ApprovalStatus.Cancelled, "requester_revoked"), (x.Status, x.FailureCode)));
        Assert.Equal(ApprovalStatus.Pending, valid.Status);
        Assert.Equal(ApprovalStatus.Executing, executing.Status);
        Assert.All(_audit.Records, x => Assert.Equal(("approvals.request.cancelled", "requester_revoked"), (x.Action, x.Details["reason"])));
        Assert.Equal(3, _audit.Records.Sum(x => int.Parse(x.Details["count"], System.Globalization.CultureInfo.InvariantCulture)));

        Forget();
        Assert.Equal(0, (await Reconcile.RunAsync(CancellationToken.None)).Cancelled);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task An_error_of_Identity_cancels_nothing_of_that_credential_and_does_not_stop_the_pass()
    {
        var unknown = Add();
        var lost = Add(OtherCredential);
        _identity.Failing.Add(AiCredentialRef.Token(Credential));
        _identity.Invalid.Add(AiCredentialRef.Token(OtherCredential));

        var result = await Reconcile.RunAsync(CancellationToken.None);

        Assert.Equal(1, result.Cancelled);
        Assert.IsType<TaskCanceledException>(Assert.Single(result.Failures));
        Assert.Equal(ApprovalStatus.Pending, unknown.Status);
        Assert.Equal(ApprovalStatus.Cancelled, lost.Status);
    }

    [Fact]
    public async Task A_revoked_Token_cancels_its_pending_requests_at_once()
    {
        var own = new[] { Add(), Add() };
        var other = Add(OtherCredential);

        await Handlers.HandleAsync(new TokenRevoked(Credential, Owner), CancellationToken.None);

        Assert.All(own, x => Assert.Equal((ApprovalStatus.Cancelled, "requester_revoked"), (x.Status, x.FailureCode)));
        Assert.Equal(ApprovalStatus.Pending, other.Status);
        SingleAudit("approvals.request.cancelled", 2);

        Forget();
        await Handlers.HandleAsync(new TokenRevoked(Credential, Owner), CancellationToken.None);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_revoked_grant_cancels_the_requests_of_that_grant()
    {
        var own = Add(Credential, kind: RequesterKind.ClientGrant, clientId: "c1");
        var other = Add(OtherCredential, kind: RequesterKind.ClientGrant, clientId: "c1");

        await Handlers.HandleAsync(new ClientGrantRevoked(Credential, Owner, "c1"), CancellationToken.None);

        Assert.Equal(ApprovalStatus.Cancelled, own.Status);
        Assert.Equal(ApprovalStatus.Pending, other.Status);
    }

    [Fact]
    public async Task A_disabled_client_cancels_the_requests_of_all_its_grants()
    {
        var own = new[]
        {
            Add(Credential, kind: RequesterKind.ClientGrant, clientId: "c1"),
            Add(OtherCredential, Guid.NewGuid(), kind: RequesterKind.ClientGrant, clientId: "c1"),
        };
        var other = Add(Guid.NewGuid(), kind: RequesterKind.ClientGrant, clientId: "c2");
        var token = Add(Guid.NewGuid());

        await Handlers.HandleAsync(new OAuthClientDisabled("c1"), CancellationToken.None);

        Assert.All(own, x => Assert.Equal(ApprovalStatus.Cancelled, x.Status));
        Assert.Equal(ApprovalStatus.Pending, other.Status);
        Assert.Equal(ApprovalStatus.Pending, token.Status);
    }

    [Fact]
    public async Task A_deactivated_user_has_the_pending_requests_cancelled()
    {
        var own = new[] { Add(), Add(OtherCredential) };
        var other = Add(Guid.NewGuid(), Guid.NewGuid());

        await Handlers.HandleAsync(new UserDeactivated(Owner, Guid.NewGuid()), CancellationToken.None);

        Assert.All(own, x => Assert.Equal(ApprovalStatus.Cancelled, x.Status));
        Assert.Equal(ApprovalStatus.Pending, other.Status);
    }

    [Fact]
    public async Task Finished_requests_are_purged_after_the_retention()
    {
        var old = Add(createdAt: Ten.AddDays(-91));
        old.Reject(Owner, Session, Ten.AddDays(-91));
        var recent = Add(createdAt: Ten.AddDays(-89));
        recent.Reject(Owner, Session, Ten.AddDays(-89));
        var pending = Add(createdAt: Ten.AddDays(-200));
        var purge = new PurgeApprovals(_repository, _settings, _time);

        Assert.Equal(1, await purge.RunAsync(CancellationToken.None));

        Assert.Equal([recent, pending], _repository.Items);
        Assert.Equal(0, await purge.RunAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Expired_nonces_are_purged()
    {
        _nonces.Expirations.AddRange([Ten.AddMinutes(-1), Ten.AddMinutes(1)]);

        Assert.Equal(1, await new PurgeConfirmationNonces(_nonces, _time).RunAsync(CancellationToken.None));

        Assert.Equal([Ten.AddMinutes(1)], _nonces.Expirations);
    }

    private sealed class FakeNonces : IConfirmationNonceStore
    {
        public List<DateTimeOffset> Expirations { get; } = [];

        public Task<bool> TryConsumeAsync(Guid jti, Guid credentialId, DateTimeOffset expiresAt, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct) =>
            Task.FromResult(Expirations.RemoveAll(x => x <= now));
    }

    private sealed class FakeIdentity : IIdentityQueries
    {
        public Task<string?> GetAiCredentialLabelAsync(AiCredentialRef credential, CancellationToken ct) =>
            throw new NotSupportedException();

        public HashSet<AiCredentialRef> Invalid { get; } = [];
        public HashSet<AiCredentialRef> Failing { get; } = [];

        public Task<CurrentPrincipal?> GetAiCredentialPrincipalAsync(AiCredentialRef credential, CancellationToken ct)
        {
            // A timeout of Identity's own, not the cancellation of the caller.
            if (Failing.Contains(credential)) throw new TaskCanceledException("Identity timed out.");
            return Task.FromResult(Invalid.Contains(credential)
                ? null
                : new CurrentPrincipal(PrincipalType.Token, credential.Id, Owner, GlobalRole.User, null, null, null));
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
