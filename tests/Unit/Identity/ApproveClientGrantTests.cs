using Xunit;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0260: validation of the scope of a consent, creation versus update of the grant.</summary>
public sealed class ApproveClientGrantTests
{
    internal static readonly Guid Folder = Guid.NewGuid(), Unreadable = Guid.NewGuid(), Readable = Guid.NewGuid(), Trashed = Guid.NewGuid();
    private static readonly ClientId Client = new("cli-1");
    private static readonly IReadOnlyList<string> Scopes = ["openid", "dc.api"];
    private readonly FakeClientGrants _grants = new();
    private readonly FakeAuditLog _audit = new();
    private readonly User _user;
    private readonly ApproveClientGrant _approve;

    public ApproveClientGrantTests()
    {
        _user = User.Create(UserId.New(), UserName.Create("ana"), "Ana", DeviceCloud.Identity.Domain.GlobalRole.User, null, DateTimeOffset.UtcNow);
        _user.Activate(DateTimeOffset.UtcNow);
        _approve = new(_grants, new AuthenticatePasswordTests.FakeUsers { User = _user }, new Validator(), new Reads(), new Settings(), _audit,
            TimeProvider.System);
    }

    private Task<ApproveClientGrantResult> ApproveAsync(string[]? nodes, string[]? actions, bool? outOfBand = null, int? ifMatch = null,
        IReadOnlyList<string>? scopes = null) =>
        _approve.ExecuteAsync(_user.Id, Client, scopes ?? Scopes, new ConsentScope(nodes, actions, outOfBand, ifMatch), null, CancellationToken.None);

    private static string[] Nodes(params Guid[] nodes) => [.. nodes.Select(n => n.ToString())];

    public static TheoryData<string[]?, string[]?, string, Guid?> Invalid() => new()
    {
        { null, ["read"], "grant_scope_required", null },
        { [], ["read"], "grant_scope_required", null },
        { Nodes(Folder), [], "grant_scope_required", null },
        { Nodes(Folder), ["read", "share"], "forbidden_scope_action", null },
        { Nodes(Folder), ["fly"], "invalid_scope", null },
        { ["no-guid"], ["read"], "invalid_scope", null },
        { [.. Enumerable.Range(0, 51).Select(_ => Guid.NewGuid().ToString())], ["read"], "invalid_scope", null },
        { Nodes(Folder, Readable), ["read"], "node_action_denied", Readable },
        { Nodes(Unreadable), ["read"], "node_not_found", Unreadable },
        { Nodes(Trashed), ["read"], "invalid_scope", Trashed },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task A_scope_that_does_not_validate_writes_no_grant(string[]? nodes, string[]? actions, string code, Guid? node)
    {
        Assert.Equal(new ApproveClientGrantResult(code, node), await ApproveAsync(nodes, actions));
        Assert.Empty(_grants.Stored);
        if (code == "node_action_denied")
            Assert.Equal(("identity.access.denied", AuditOutcome.Denied), (_audit.Records.Single().Action, _audit.Records.Single().Outcome));
    }

    [Fact]
    public async Task The_first_consent_creates_the_grant_and_audits_its_scope()
    {
        Assert.Null((await ApproveAsync(Nodes(Folder), ["read", "history"])).ErrorCode);
        var grant = Assert.Single(_grants.Stored);
        Assert.Equal((_user.Id, Client.Value, 1, false), (grant.UserId, grant.ClientId, grant.Version, grant.RequireOutOfBandApproval));
        Assert.Equal([Folder], grant.Scope.ScopeNodeIds);
        Assert.Equal(Scopes, grant.GrantedScopes);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(("identity.client_grant.created", AuditOutcome.Succeeded, grant.Id.Value), (record.Action, record.Outcome, record.TargetId!.Value));
        Assert.Equal(Folder.ToString(), record.Details!["scopeNodeIds"]);
    }

    [Fact]
    public async Task A_second_consent_updates_the_grant_joins_the_scopes_and_keeps_the_out_of_band_flag()
    {
        await ApproveAsync(Nodes(Folder), ["read"], outOfBand: true);
        Assert.Null((await ApproveAsync(Nodes(Folder), ["read", "write"], ifMatch: 1, scopes: ["openid", "offline_access"])).ErrorCode);
        var grant = Assert.Single(_grants.Stored);
        Assert.Equal((2, true), (grant.Version, grant.RequireOutOfBandApproval));
        Assert.Equal(["openid", "dc.api", "offline_access"], grant.GrantedScopes);
        var record = _audit.Records[^1];
        Assert.Equal("identity.client_grant.updated", record.Action);
        Assert.Equal(("read", "read write"), (record.Details!["previousScopeActions"], record.Details["scopeActions"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stale_ifMatch_changes_nothing(bool live)
    {
        if (live)
            _grants.Seed(_user.Id, Client, DateTimeOffset.UtcNow);
        Assert.Equal("grant_version_mismatch", (await ApproveAsync(Nodes(Folder), ["read"], ifMatch: 3)).ErrorCode);
        Assert.Equal(live ? [1] : [], _grants.Stored.Select(g => g.Version));
    }

    internal sealed class Validator : ITokenScopeValidator
    {
        public Task<TokenScopeValidation> ValidateAsync(CurrentPrincipal issuer, IReadOnlyCollection<Guid> scopeNodeIds, CancellationToken ct) =>
            Task.FromResult<TokenScopeValidation>(scopeNodeIds.FirstOrDefault(n => n != Folder) is var bad && bad == Guid.Empty
                ? new TokenScopeValidation.Valid()
                : bad == Trashed ? new TokenScopeValidation.InvalidScope(bad) : new TokenScopeValidation.Denied(bad));
    }

    internal sealed class Reads : IAuthorizationService
    {
        public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct) =>
            Task.FromResult<AuthorizationDecision>(nodeId == Unreadable
                ? new AuthorizationDecision.Denied(DenialReason.NodeNotFound)
                : new AuthorizationDecision.Allowed(false));
    }

    internal sealed class Settings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new();
    }
}
