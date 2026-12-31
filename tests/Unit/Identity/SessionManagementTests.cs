using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Sessions;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0024: session validation (state, stamp), revocation of Sessions and audit of reuse (ADR-0017, application layer).</summary>
public sealed class SessionManagementTests
{
    private static readonly ClientId Pwa = new("devicecloud-pwa");

    private sealed class FakeUsers : IUserRepository
    {
        public User? User { get; set; }
        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(User is not null && User.Id == id ? User : null);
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

    private sealed class FakeProvider : IIdentityProvider
    {
        public List<SessionInfo> Sessions { get; } = [];
        public List<SessionId> Revoked { get; } = [];
        public List<SessionQuery> Queries { get; } = [];

        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct)
        {
            Queries.Add(query);
            IEnumerable<SessionInfo> result = Sessions;
            if (query.UserId is { } user) result = result.Where(s => s.UserId == user);
            if (query.Status is { } status) result = result.Where(s => s.Status == status);
            if (query.Kinds is { } kinds) result = result.Where(s => kinds.Contains(s.Kind));
            return Task.FromResult<IReadOnlyList<SessionInfo>>(result.ToList());
        }

        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct)
        {
            Revoked.Add(id);
            return Task.FromResult(true);
        }

        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => throw new NotSupportedException();
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private readonly FakeUsers _users = new();
    private readonly FakeProvider _provider = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    private readonly FakeClientGrants _grants = new();

    private IdentityGrantService Grants() => new(null!, new ValidateSession(_users, null!, _grants, _clock), null!, null!, null!, _provider, _audit, _clock, _grants);

    /// <summary>A Session of a third-party client is only accepted with a live grant (issue 0259).</summary>
    private SessionSubject WithGrant(SessionSubject subject) => subject.Kind == SessionKind.OAuthClient
        ? subject with { GrantId = _grants.Seed(subject.UserId, subject.ClientId, _clock.GetUtcNow()).Id.Value }
        : subject;

    private User ActiveUser(GlobalRole role = GlobalRole.User)
    {
        var user = User.Create(UserId.New(), UserName.Create("Diego"), "Diego", role, null, _clock.GetUtcNow());
        user.Activate(_clock.GetUtcNow());
        _users.User = user;
        return user;
    }

    private static SessionSubject Subject(User user, SessionKind kind = SessionKind.Pwa, string? stamp = null, GlobalRole role = GlobalRole.User) =>
        new(user.Id, role, kind, null, Pwa, stamp ?? user.SecurityStamp);

    private SessionInfo Session(UserId owner, SessionKind kind = SessionKind.Pwa, SessionStatus status = SessionStatus.Active, DeviceId? device = null) =>
        new(SessionId.New(), kind, owner, device, kind == SessionKind.Device ? new ClientId("devicecloud-agent") : Pwa,
            _clock.GetUtcNow().AddDays(-1), _clock.GetUtcNow().AddMinutes(-5), status, null);

    // Escenario: SecurityStamp cambiado en una Sesión Pwa (validación)
    [Theory]
    [InlineData(SessionKind.Pwa)]
    [InlineData(SessionKind.OAuthClient)]
    public async Task A_session_of_an_active_user_with_the_same_stamp_is_granted_with_the_current_role(SessionKind kind)
    {
        var user = ActiveUser(GlobalRole.Admin);

        var decision = await Grants().ValidateSessionAsync(WithGrant(Subject(user, kind, role: GlobalRole.User)), CancellationToken.None);

        Assert.Equal(GlobalRole.Admin, Assert.IsType<GrantDecision.Granted>(decision).Subject.Role);
    }

    [Theory]
    [InlineData(SessionKind.Pwa)]
    [InlineData(SessionKind.OAuthClient)]
    public async Task A_changed_stamp_denies_the_session(SessionKind kind)
    {
        var user = ActiveUser();
        var stale = Subject(user, kind, stamp: user.SecurityStamp);
        user.ChangeRole(GlobalRole.Admin); // regenerates the stamp

        var decision = await Grants().ValidateSessionAsync(stale, CancellationToken.None);

        Assert.Equal(GrantDenialReason.SecurityStampChanged, Assert.IsType<GrantDecision.Denied>(decision).Reason);
    }

    [Fact]
    public async Task A_deactivated_or_unknown_user_denies_the_session()
    {
        var user = ActiveUser();
        var subject = Subject(user);
        user.Deactivate(UserId.New(), _clock.GetUtcNow());
        Assert.Equal(GrantDenialReason.UserNotActive, Assert.IsType<GrantDecision.Denied>(await Grants().ValidateSessionAsync(subject, CancellationToken.None)).Reason);

        _users.User = null;
        Assert.Equal(GrantDenialReason.InvalidGrant, Assert.IsType<GrantDecision.Denied>(await Grants().ValidateSessionAsync(subject, CancellationToken.None)).Reason);
    }

    // Escenario: reutilización de un refresh token
    [Fact]
    public async Task Reuse_revokes_the_session_and_audits_reuse_detected_as_the_system()
    {
        var user = ActiveUser();
        var session = SessionId.New();

        await Grants().OnRefreshTokenReuseDetectedAsync(session, Subject(user), CancellationToken.None);

        Assert.Equal([session], _provider.Revoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.SessionReuseDetected, record.Action);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(session.Value, record.TargetId);
        Assert.Equal(user.Id.Value.ToString(), record.Details["userId"]);
        Assert.Equal("pwa", record.Details["kind"]);
        Assert.Equal(_clock.GetUtcNow(), record.At);
    }

    [Fact]
    public async Task An_invalidated_session_is_revoked_and_audited_with_the_reason()
    {
        var user = ActiveUser();
        var session = SessionId.New();

        await Grants().OnSessionInvalidatedAsync(session, Subject(user), GrantDenialReason.SecurityStampChanged, CancellationToken.None);

        Assert.Equal([session], _provider.Revoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.SessionRevoked, record.Action);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal(session.Value, record.TargetId);
        Assert.Equal("security_stamp_changed", record.Details["reason"]);
    }

    [Fact]
    public async Task A_token_revoked_by_its_client_revokes_the_session_and_audits_it_as_the_user()
    {
        var user = ActiveUser();
        var session = SessionId.New();

        await Grants().OnTokenRevokedAsync(session, user.Id, CancellationToken.None);

        Assert.Equal([session], _provider.Revoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.SessionRevoked, record.Action);
        Assert.Equal(AuditPrincipal.User(user.Id.Value), record.Principal);
        Assert.Equal("token_revoked", record.Details["reason"]);
    }

    // Escenario: revocar otra Sesión propia / ajena
    [Fact]
    public async Task Listing_returns_only_the_active_sessions_of_the_user_and_marks_the_current_one()
    {
        var me = ActiveUser();
        var mine1 = Session(me.Id);
        var mine2 = Session(me.Id);
        var device = Session(me.Id, SessionKind.Device, device: DeviceId.New());
        _provider.Sessions.AddRange([mine1, mine2, device, Session(me.Id, status: SessionStatus.Revoked), Session(UserId.New())]);

        var list = await new ListOwnSessions(_provider).ExecuteAsync(me.Id.Value, mine2.Id.Value, CancellationToken.None);

        Assert.Equal(new[] { mine1.Id.Value, mine2.Id.Value, device.Id.Value }.Order(), list.Select(s => s.Id).Order());
        Assert.Equal([mine2.Id.Value], list.Where(s => s.Current).Select(s => s.Id));
        Assert.Equal("device", list.Single(s => s.Id == device.Id.Value).Kind);
        Assert.Equal(device.DeviceId!.Value.Value, list.Single(s => s.Id == device.Id.Value).DeviceId);
        Assert.Equal("pwa", list.Single(s => s.Id == mine1.Id.Value).Kind);
    }

    [Fact]
    public async Task Revoking_an_own_session_revokes_it_and_audits_as_the_user()
    {
        var me = ActiveUser();
        var other = Session(me.Id);
        _provider.Sessions.Add(other);

        var found = await new RevokeOwnSession(_provider, _audit, _clock).ExecuteAsync(me.Id.Value, other.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(found);
        Assert.Equal([other.Id], _provider.Revoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.SessionRevoked, record.Action);
        Assert.Equal(AuditPrincipal.User(me.Id.Value), record.Principal);
        Assert.Equal(other.Id.Value, record.TargetId);
        Assert.Equal("user_request", record.Details["reason"]);
        Assert.Equal("192.0.2.1", record.SourceAddress);
    }

    [Fact]
    public async Task Revoking_a_session_of_someone_else_a_missing_one_or_a_Device_one_is_not_found_and_changes_nothing()
    {
        var me = ActiveUser();
        var foreign = Session(UserId.New());
        var device = Session(me.Id, SessionKind.Device, device: DeviceId.New());
        _provider.Sessions.AddRange([foreign, device]);
        var useCase = new RevokeOwnSession(_provider, _audit, _clock);

        Assert.False(await useCase.ExecuteAsync(me.Id.Value, foreign.Id.Value, null, CancellationToken.None));
        Assert.False(await useCase.ExecuteAsync(me.Id.Value, Guid.NewGuid(), null, CancellationToken.None));
        Assert.False(await useCase.ExecuteAsync(me.Id.Value, device.Id.Value, null, CancellationToken.None));

        Assert.Empty(_provider.Revoked);
        Assert.Empty(_audit.Records);
    }

    // Escenario: cierre de sesión
    [Fact]
    public async Task Logout_revokes_the_current_session_and_audits_it()
    {
        var me = ActiveUser();
        var current = SessionId.New();

        await new Logout(_provider, _audit, _clock).ExecuteAsync(me.Id.Value, current.Value, null, CancellationToken.None);

        Assert.Equal([current], _provider.Revoked);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.SessionRevoked, record.Action);
        Assert.Equal(AuditPrincipal.User(me.Id.Value), record.Principal);
        Assert.Equal("logout", record.Details["reason"]);
    }
}
