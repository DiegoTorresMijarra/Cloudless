using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Clients;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Queries;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0259: the client grant, how a Session of a third-party client depends on it, its revocation and the migration.</summary>
public sealed class ClientGrantTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly ClientId Client = new("cli-ia");

    private sealed class Users : IUserRepository
    {
        public User? User { get; set; }
        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(User?.Id == id ? User : null);
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateAsync(User user, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => throw new NotSupportedException();
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) => throw new NotSupportedException();
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly Users _users = new();
    private readonly FakeClientGrants _grants = new();
    private readonly FakeGrantEvents _events = new();
    private readonly FakeIdentityProvider _provider = new();
    private readonly FakeAuditLog _audit = new();
    private readonly User _ana;

    public ClientGrantTests()
    {
        _ana = User.Create(UserId.New(), UserName.Create("ana"), "Ana", GlobalRole.User, null, _clock.GetUtcNow());
        _ana.Activate(_clock.GetUtcNow());
        _users.User = _ana;
    }

    private static ClientGrant Create(Guid[] nodes, string[] actions, int maxNodes = 50) =>
        ClientGrant.Create(ClientGrantId.New(), UserId.New(), "cli-ia", nodes, actions, ["dc.mcp"], true, maxNodes, DateTimeOffset.UnixEpoch);

    private static string Code(Action act) => Assert.Throws<IdentityDomainException>(act).Code;

    [Theory]
    [InlineData("read")]
    [InlineData("write")]
    [InlineData("delete")]
    [InlineData("history")]
    public void A_grant_accepts_each_non_sensitive_action(string action) =>
        Assert.Equal(action, Assert.Single(Create([Guid.NewGuid()], [action]).Scope.ScopeActions).Value);

    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public void A_grant_never_holds_a_sensitive_action(string action) =>
        Assert.Equal("forbidden_scope_action", Code(() => Create([Guid.NewGuid()], ["read", action])));

    [Fact]
    public void A_grant_needs_folders_and_actions()
    {
        Assert.Equal("grant_scope_required", Code(() => Create([], ["read"])));
        Assert.Equal("grant_scope_required", Code(() => Create([Guid.NewGuid()], [])));
    }

    [Fact]
    public void The_folders_of_a_grant_are_bounded()
    {
        var nodes = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray();

        Assert.Equal(50, Create(nodes[..50], ["read"]).Scope.ScopeNodeIds.Count);
        Assert.Equal("invalid_scope", Code(() => Create(nodes, ["read"])));
    }

    [Fact]
    public void Consenting_again_replaces_the_scope_accumulates_the_oauth_scopes_and_moves_the_version()
    {
        var grant = Create([Guid.NewGuid()], ["read"]);
        var node = Guid.NewGuid();

        grant.Update([node], ["write"], ["dc.api"], false, 50, DateTimeOffset.UnixEpoch.AddDays(1));

        Assert.Equal([node], grant.Scope.ScopeNodeIds);
        Assert.Equal(["write"], grant.Scope.ScopeActions.Select(a => a.Value));
        Assert.True(grant.Covers(["dc.mcp", "dc.api"]));
        Assert.False(grant.Covers(["openid"]));
        Assert.False(grant.RequireOutOfBandApproval);
        Assert.Equal(2, grant.Version);
    }

    private ValidateSession Validation() => new(_users, null!, _grants, _clock);

    private SessionSubject Subject(Guid? grant) =>
        new(_ana.Id, GlobalRole.User, SessionKind.OAuthClient, null, Client, _ana.SecurityStamp) { GrantId = grant };

    [Fact]
    public async Task A_session_carries_the_scope_its_grant_has_now_and_touches_it_once_a_minute()
    {
        var node = Guid.NewGuid();
        var grant = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow(), [node], ["read"]);

        var first = Assert.IsType<GrantDecision.Granted>(await Validation().ExecuteAsync(Subject(grant.Id.Value), Ct)).Subject.Grant!;

        Assert.Equal(grant.Id, first.Id);
        Assert.Equal([node], first.Scope.ScopeNodeIds);
        Assert.Equal(["read"], first.Scope.ScopeActions.Select(a => a.Value));
        Assert.True(first.RequireOutOfBandApproval);

        grant.Update([node], ["read", "write"], ["dc.mcp"], true, 50, _clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromSeconds(30));
        var second = Assert.IsType<GrantDecision.Granted>(await Validation().ExecuteAsync(Subject(grant.Id.Value), Ct)).Subject.Grant!;

        Assert.Equal(["read", "write"], second.Scope.ScopeActions.Select(a => a.Value));
        Assert.Equal(1, _grants.Touches);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("unknown")]
    [InlineData("revoked")]
    [InlineData("other_user")]
    [InlineData("other_client")]
    public async Task A_session_without_a_live_grant_of_its_user_and_client_is_refused(string situation)
    {
        var owner = situation == "other_user" ? UserId.New() : _ana.Id;
        var client = situation == "other_client" ? new ClientId("another") : Client;
        var grant = _grants.Seed(owner, client, _clock.GetUtcNow());
        if (situation == "revoked") await _grants.RevokeAsync(grant.Id, _ana.Id, _clock.GetUtcNow(), Ct);

        var decision = await Validation().ExecuteAsync(
            Subject(situation switch { "none" => null, "unknown" => Guid.NewGuid(), _ => grant.Id.Value }), Ct);

        Assert.Equal(GrantDenialReason.ClientGrantMissing, Assert.IsType<GrantDecision.Denied>(decision).Reason);
    }

    private Task<CurrentPrincipal?> Principal(Guid grant) =>
        new IdentityQueries(_users, null!, null!, _provider, null!, _clock, _grants).GetAiCredentialPrincipalAsync(AiCredentialRef.ClientGrant(grant), Ct);

    private void RegisterAiClient(params string[] scopes)
    {
        _provider.Clients.RemoveAll(c => c.ClientId == Client);
        _provider.Clients.Add(new(Client, "IA", OAuthClientKind.ThirdParty, ["http://127.0.0.1/callback"], scopes, true, DateTimeOffset.UnixEpoch, null));
    }

    // A disabling cut halfway leaves the grant alive: the client is what says nobody speaks for it any more.
    [Theory]
    [InlineData("disabled")]
    [InlineData("without_dc_mcp")]
    [InlineData("gone")]
    public async Task A_grant_of_a_client_that_can_no_longer_act_as_an_AI_has_no_current_principal(string situation)
    {
        var grant = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        RegisterAiClient(situation == "without_dc_mcp" ? ["openid", "dc.api"] : ["openid", "dc.mcp"]);
        var index = _provider.Clients.FindIndex(c => c.ClientId == Client);
        if (situation == "disabled") _provider.Clients[index] = _provider.Clients[index] with { DisabledAt = _clock.GetUtcNow() };
        if (situation == "gone") _provider.Clients.RemoveAt(index);

        Assert.Null(await Principal(grant.Id.Value));
    }

    [Fact]
    public async Task A_live_grant_has_a_current_principal_and_a_revoked_one_or_one_of_a_deactivated_user_has_none()
    {
        var node = Guid.NewGuid();
        var grant = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow(), [node], ["read"]);
        RegisterAiClient("openid", "dc.mcp");

        var principal = (await Principal(grant.Id.Value))!;

        Assert.Equal((PrincipalType.User, _ana.Id.Value, SessionKind.OAuthClient), (principal.Type, principal.UserId, principal.SessionKind!.Value));
        Assert.Equal(("cli-ia", (Guid?)grant.Id.Value, true), (principal.ClientId, principal.GrantId, principal.RequireOutOfBandApproval));
        Assert.Equal([node], principal.Scope!.ScopeNodeIds);
        Assert.Equal(["read"], principal.Scope.ScopeActions);

        _ana.Deactivate(UserId.New(), _clock.GetUtcNow());
        Assert.Null(await Principal(grant.Id.Value));

        _ana.Reactivate(hasPassword: true);
        await _grants.RevokeAsync(grant.Id, _ana.Id, _clock.GetUtcNow(), Ct);
        Assert.Null(await Principal(grant.Id.Value));
        Assert.Null(await Principal(Guid.NewGuid()));
    }

    private SessionInfo Session(UserId user, ClientId client, SessionKind kind = SessionKind.OAuthClient, ClientGrant? grant = null)
    {
        var session = new SessionInfo(SessionId.New(), kind, user, null, client, _clock.GetUtcNow(), _clock.GetUtcNow(), SessionStatus.Active, null)
        {
            GrantId = grant?.Id.Value,
        };
        _provider.Sessions.Add(session);
        return session;
    }

    private SessionStatus Status(SessionInfo session) => _provider.Sessions.Single(s => s.Id == session.Id).Status;

    private RevokeClientGrant Revoke() => new(_grants, _provider, _events, _audit, _clock);

    [Fact]
    public async Task Revoking_a_grant_closes_the_sessions_of_the_pair_audits_and_publishes()
    {
        var grant = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        var session = Session(_ana.Id, Client, grant: grant);

        Assert.True(await Revoke().ExecuteAsync(grant.Id.Value, _ana.Id, "user_revoked", null, Ct));

        Assert.True(grant.IsRevoked);
        Assert.Equal(SessionStatus.Revoked, Status(session));
        var record = Assert.Single(_audit.Records, r => r.Action == "identity.client_grant.revoked");
        Assert.Equal((grant.Id.Value, AuditOutcome.Succeeded, "user_revoked"), (record.TargetId!.Value, record.Outcome, record.Details["reason"]));
        Assert.Equal([new ClientGrantRevoked(grant.Id.Value, _ana.Id.Value, "cli-ia")], _events.Published);
    }

    [Fact]
    public async Task A_retry_completes_an_interrupted_revocation_and_replays_its_audit_and_event_once()
    {
        var grant = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        var session = Session(_ana.Id, Client, grant: grant);
        // The process dies right after the grant is marked: nothing audited or published, the Session is left open.
        await _grants.RevokeAsync(grant.Id, _ana.Id, _clock.GetUtcNow(), Ct);

        Assert.True(await Revoke().ExecuteAsync(grant.Id.Value, _ana.Id, "user_revoked", null, Ct));
        Assert.True(await Revoke().ExecuteAsync(grant.Id.Value, _ana.Id, "user_revoked", null, Ct));

        Assert.Equal(SessionStatus.Revoked, Status(session));
        Assert.Single(_audit.Records, r => r.Action == "identity.client_grant.revoked");
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task Revoking_a_grant_closes_its_own_sessions_even_after_the_client_was_granted_again()
    {
        var first = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        var old = Session(_ana.Id, Client, grant: first);
        await _grants.RevokeAsync(first.Id, _ana.Id, _clock.GetUtcNow(), Ct);
        var second = _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        var fresh = Session(_ana.Id, Client, grant: second);

        Assert.True(await Revoke().ExecuteAsync(first.Id.Value, _ana.Id, "user_revoked", null, Ct));

        Assert.Equal(SessionStatus.Revoked, Status(old));
        Assert.Equal(SessionStatus.Active, Status(fresh));
    }

    [Fact]
    public async Task A_migration_that_fails_midway_still_audits_what_it_revoked()
    {
        Session(_ana.Id, new ClientId("old-client"));
        Session(UserId.New(), new ClientId("old-client"));
        var migration = new RevokeSessionsWithoutGrant(new KindFiltering(_provider) { RevocationsBeforeFailing = 1 }, _grants, _audit, _clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => migration.ExecuteAsync(Ct));

        var record = Assert.Single(_audit.Records);
        Assert.Equal(("grant_migration", "1"), (record.Details["reason"], record.Details["count"]));
    }

    [Fact]
    public async Task The_migration_closes_the_third_party_sessions_without_grant_once_and_leaves_the_rest()
    {
        var orphan = Session(_ana.Id, new ClientId("old-client"));
        var second = Session(UserId.New(), new ClientId("old-client"));
        _grants.Seed(_ana.Id, Client, _clock.GetUtcNow());
        var granted = Session(_ana.Id, Client);
        var pwa = Session(_ana.Id, new ClientId("devicecloud-pwa"), SessionKind.Pwa);
        var agent = Session(_ana.Id, new ClientId("devicecloud-agent"), SessionKind.Device);
        var migration = new RevokeSessionsWithoutGrant(new KindFiltering(_provider), _grants, _audit, _clock);

        Assert.Equal(2, await migration.ExecuteAsync(Ct));
        Assert.Equal(0, await migration.ExecuteAsync(Ct));

        Assert.Equal([SessionStatus.Revoked, SessionStatus.Revoked, SessionStatus.Active, SessionStatus.Active, SessionStatus.Active],
            new[] { orphan, second, granted, pwa, agent }.Select(Status));
        var record = Assert.Single(_audit.Records);
        Assert.Equal((IdentityAuditActions.SessionRevoked, "grant_migration", "2"), (record.Action, record.Details["reason"], record.Details["count"]));
    }

    /// <summary>The fake provider ignores the kind filter; the real one does not, and the migration relies on it.</summary>
    private sealed class KindFiltering(FakeIdentityProvider inner) : IIdentityProvider
    {
        public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) =>
            [.. (await inner.ListSessionsAsync(query, ct)).Where(s => query.Kinds is null || query.Kinds.Contains(s.Kind))];

        public int? RevocationsBeforeFailing { get; set; }
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) =>
            RevocationsBeforeFailing-- == 0 ? throw new InvalidOperationException("unavailable") : inner.RevokeSessionAsync(id, ct);
        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) => inner.RevokeSessionsAsync(query, ct);
        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration r, CancellationToken ct) => inner.RegisterClientAsync(r, ct);
        public Task UpdateClientAsync(ClientId id, OAuthClientUpdate u, CancellationToken ct) => inner.UpdateClientAsync(id, u, ct);
        public Task DisableClientAsync(ClientId id, CancellationToken ct) => inner.DisableClientAsync(id, ct);
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId id, string secret, CancellationToken ct) => inner.RotateClientSecretAsync(id, secret, ct);
        public Task MarkDisableAuditedAsync(ClientId id, CancellationToken ct) => inner.MarkDisableAuditedAsync(id, ct);
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => inner.ListClientsAsync(ct);
    }
}
