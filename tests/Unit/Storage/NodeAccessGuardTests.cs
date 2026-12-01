using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0049 (storage.md 5.1, 7.2): a denial becomes <c>node_action_denied</c> and <c>storage.access.denied</c>; a superadmin in a foreign Space is audited.</summary>
public class NodeAccessGuardTests
{
    private sealed class FixedDecision(AuthorizationDecision decision) : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult(decision);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Node = Guid.NewGuid();

    private static (NodeAccessGuard Guard, FakeAuditLog Log) Create(AuthorizationDecision decision)
    {
        var log = new FakeAuditLog();
        return (new NodeAccessGuard(new FixedDecision(decision), log, new FakeTimeProvider(Now)), log);
    }

    private static CurrentPrincipal User() { var id = Guid.NewGuid(); return new(PrincipalType.User, id, id, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa); }

    [Fact]
    public async Task An_allowed_decision_writes_nothing()
    {
        var (guard, log) = Create(new AuthorizationDecision.Allowed(false));

        var result = await guard.RequireAsync(User(), NodeActions.Read, Node, null, CancellationToken.None);

        Assert.True(result.IsAllowed);
        Assert.Null(result.ErrorCode);
        Assert.Empty(log.Records);
    }

    [Fact]
    public async Task A_denial_answers_node_action_denied_and_audits_storage_access_denied()
    {
        var (guard, log) = Create(new AuthorizationDecision.Denied(DenialReason.NotPermitted));
        var principal = User();

        var result = await guard.RequireAsync(principal, NodeActions.Read, Node, "10.0.0.7", CancellationToken.None);

        Assert.False(result.IsAllowed);
        Assert.Equal("node_action_denied", result.ErrorCode);
        var record = Assert.Single(log.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(Node, record.NodeId);
        Assert.Equal(Now, record.At);
        Assert.Equal(AuditPrincipal.User(principal.UserId), record.Principal);
        Assert.Equal("read", record.Details["action"]);
        Assert.Equal("NotPermitted", record.Details["reason"]);
        Assert.Equal("10.0.0.7", record.SourceAddress);
    }

    [Fact]
    public async Task A_superadmin_in_a_foreign_Space_is_audited_as_such()
    {
        var (guard, log) = Create(new AuthorizationDecision.Allowed(true));

        var result = await guard.RequireAsync(User(), NodeActions.Read, Node, null, CancellationToken.None);

        Assert.True(result.IsAllowed);
        var record = Assert.Single(log.Records);
        Assert.Equal(StorageAuditActions.SuperadminAccess, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
    }

    [Fact]
    public async Task The_audit_principal_of_a_Device_and_a_Token_names_their_user()
    {
        var (guard, log) = Create(new AuthorizationDecision.Denied(DenialReason.SensitiveActionNotAllowed));
        var user = Guid.NewGuid();
        var device = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), user, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), user, GlobalRole.User, new TokenScope([], []), null, null);

        await guard.RequireAsync(device, NodeActions.Share, Node, null, CancellationToken.None);
        await guard.RequireAsync(token, NodeActions.Share, Node, null, CancellationToken.None);

        Assert.Equal([AuditPrincipal.Device(device.PrincipalId, user), AuditPrincipal.Token(token.PrincipalId, user)], log.Records.Select(r => r.Principal));
    }
}
