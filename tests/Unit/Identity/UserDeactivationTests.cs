using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0033: DeactivateUser and ReactivateUser with fakes (ADR-0017, application layer): order, provider failure, events and audit.</summary>
public sealed class UserDeactivationTests
{
    private const string Source = "192.0.2.7";

    /// <summary>Shared journal of the side effects, to check their order.</summary>
    private sealed class Steps
    {
        public List<string> Done { get; } = [];
    }

    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public HashSet<Guid> WithPassword { get; } = [];
        public int Updates { get; private set; }

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => Task.FromResult(Users.Values.FirstOrDefault(u => u.NormalizedUserName == name));
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<User>>([.. Users.Values]);
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => Task.FromResult(Users.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));
        public Task AddAsync(User user, CancellationToken ct) { Users[user.Id.Value] = user; return Task.CompletedTask; }
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddAsync(user, ct);
        public Task UpdateAsync(User user, CancellationToken ct) { Updates++; return Task.CompletedTask; }

        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) =>
            Task.FromResult(WithPassword.Contains(userId.Value)
                ? UserCredential.CreatePassword(UserCredentialId.New(), userId, "$argon2id$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2g", DateTimeOffset.UnixEpoch)
                : null);

        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => Task.FromResult(true);
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeStore(Steps steps) : IUserDeactivationStore
    {
        public List<(UserId User, UserStatus Status, UserId? By, DateTimeOffset? At)> Saved { get; } = [];
        public UserDeactivationOutcome Outcome { get; set; } = new([], []);
        public bool Conflict { get; set; }

        public Task<UserDeactivationOutcome> SaveDeactivationAsync(User deactivated, CancellationToken ct)
        {
            if (Conflict) throw new IdentityConcurrencyException("changed");
            steps.Done.Add("store");
            Saved.Add((deactivated.Id, deactivated.Status, deactivated.DeactivatedByUserId, deactivated.DeactivatedAt));
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FakeProvider(Steps steps) : IIdentityProvider
    {
        public List<SessionQuery> Revocations { get; } = [];
        public bool Fail { get; set; }

        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<SessionInfo>>([]);
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => Task.FromResult(true);

        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct)
        {
            steps.Done.Add("sessions");
            if (Fail) throw new InvalidOperationException("provider down");
            Revocations.Add(query);
            return Task.FromResult(3);
        }

        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => throw new NotSupportedException();
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeEvents(Steps steps) : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];

        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct)
        {
            steps.Done.Add("event:" + @event.GetType().Name);
            Published.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class JournaledAudit(Steps steps) : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            // Same guard as the real audit log: a Details key that looks like a secret is a programming error.
            AuditDetailsSanitizer.EnsureNoSecrets(record.Details);
            steps.Done.Add("audit:" + record.Action);
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly Steps _steps = new();
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeStore _store;
    private readonly FakeProvider _provider;
    private readonly FakeEvents _events;
    private readonly JournaledAudit _audit;
    private readonly User _root;
    private readonly User _admin;
    private readonly User _otherAdmin;
    private readonly User _lucia;
    private readonly User _diego;

    public UserDeactivationTests()
    {
        _store = new FakeStore(_steps);
        _provider = new FakeProvider(_steps);
        _events = new FakeEvents(_steps);
        _audit = new JournaledAudit(_steps);
        _root = Add("root", GlobalRole.Superadmin);
        _admin = Add("ana", GlobalRole.Admin);
        _otherAdmin = Add("berta", GlobalRole.Admin);
        _lucia = Add("lucia", GlobalRole.User);
        _diego = Add("diego", GlobalRole.User);
    }

    private User Add(string name, GlobalRole role, bool active = true, bool password = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        if (password) _users.WithPassword.Add(user.Id.Value);
        return user;
    }

    private readonly FakeClientGrants _grants = new();

    private Task<UserCommandResult> Deactivate(User actor, Guid target) =>
        new DeactivateUser(_users, _store, _provider, _events, _audit, _clock, _scope, _grants).ExecuteAsync(actor.Id.Value, target, Source, CancellationToken.None);

    private Task<UserCommandResult> Reactivate(User actor, Guid target) =>
        new ReactivateUser(_users, _events, _audit, _clock, _scope).ExecuteAsync(actor.Id.Value, target, Source, CancellationToken.None);

    private AuditRecord Denied() => Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.AccessDenied);

    private void AssertNothingChanged()
    {
        Assert.Empty(_store.Saved);
        Assert.Empty(_provider.Revocations);
        Assert.Empty(_events.Published);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.UserDeactivated);
    }

    // Issue 0259: the store revokes the grants with the user; the use case audits and publishes each one.
    [Fact]
    public async Task Deactivating_a_user_audits_and_publishes_each_revoked_grant()
    {
        var grant = _grants.Seed(_lucia.Id, new ClientId("cli-ia"), _clock.GetUtcNow());
        _store.Outcome = new UserDeactivationOutcome([], []) { RevokedGrants = [grant.Id] };

        Assert.True((await Deactivate(_root, _lucia.Id.Value)).Succeeded);

        var record = Assert.Single(_audit.Records, r => r.Action == "identity.client_grant.revoked");
        Assert.Equal((grant.Id.Value, "user_deactivated"), (record.TargetId!.Value, record.Details["reason"]));
        Assert.Contains(new ClientGrantRevoked(grant.Id.Value, _lucia.Id.Value, "cli-ia"), _events.Published);
    }

    // Issue 0080: desactivar/reactivar solo asignados
    [Fact]
    public async Task An_admin_deactivating_or_reactivating_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        _scope.Restrict();

        var deactivate = await Deactivate(_admin, _lucia.Id.Value);
        var reactivate = await Reactivate(_admin, _lucia.Id.Value);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, deactivate.ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, reactivate.ErrorCode);
        AssertNothingChanged();
        Assert.Equal(2, _audit.Records.Count(r => r.Action == IdentityAuditActions.AccessDenied));
        Assert.Equal(UserStatus.Active, _lucia.Status);
    }

    [Fact]
    public async Task An_admin_deactivating_an_assigned_user_succeeds()
    {
        _scope.Restrict(_lucia.Id.Value);

        Assert.True((await Deactivate(_admin, _lucia.Id.Value)).Succeeded);
    }

    // Escenario: desactivar un usuario
    [Fact]
    public async Task The_superadmin_deactivates_lucia_in_one_store_call_then_revokes_all_her_sessions_audits_and_publishes()
    {
        var stamp = _lucia.SecurityStamp;
        var device = DeviceId.New();
        var token = TokenId.New();
        _store.Outcome = new UserDeactivationOutcome([device], [token]);

        var result = await Deactivate(_root, _lucia.Id.Value);

        Assert.True(result.Succeeded);
        Assert.Equal(UserStatus.Deactivated, _lucia.Status);
        Assert.NotEqual(stamp, _lucia.SecurityStamp);
        var saved = Assert.Single(_store.Saved);
        Assert.Equal((_lucia.Id, UserStatus.Deactivated, (UserId?)_root.Id, (DateTimeOffset?)_clock.GetUtcNow()), saved);

        // Every kind of Session of the user (Pwa, Device, OAuthClient): no kind filter, no exception.
        var query = Assert.Single(_provider.Revocations);
        Assert.Equal(_lucia.Id, query.UserId);
        Assert.Null(query.Kinds);
        Assert.Null(query.DeviceId);
        Assert.Null(query.ExceptSessionId);

        var audited = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.UserDeactivated, audited.Action);
        Assert.Equal(AuditOutcome.Succeeded, audited.Outcome);
        Assert.Equal(AuditPrincipal.User(_root.Id.Value), audited.Principal);
        Assert.Equal(_lucia.Id.Value, audited.TargetId);
        Assert.Equal(Source, audited.SourceAddress);
        Assert.Equal("1", audited.Details["revokedDevices"]);
        Assert.Equal("1", audited.Details["revokedApiCredentials"]);
        Assert.Equal("3", audited.Details["revokedSessions"]);

        Assert.Equal(
            [new UserDeactivated(_lucia.Id.Value, _root.Id.Value), new DeviceRevoked(device.Value, _lucia.Id.Value), new TokenRevoked(token.Value, _lucia.Id.Value)],
            _events.Published);
        // The module transaction first, then the Sessions of the adapter, then audit and events (after the commit).
        Assert.Equal(["store", "sessions", "audit:" + IdentityAuditActions.UserDeactivated, "event:UserDeactivated", "event:DeviceRevoked", "event:TokenRevoked"],
            _steps.Done);
    }

    [Fact]
    public async Task An_admin_deactivates_a_user_and_a_pending_user_can_be_deactivated_too()
    {
        var pending = Add("nuevo", GlobalRole.User, active: false, password: false);

        Assert.True((await Deactivate(_admin, _lucia.Id.Value)).Succeeded);
        Assert.True((await Deactivate(_admin, pending.Id.Value)).Succeeded);

        Assert.Equal(UserStatus.Deactivated, _lucia.Status);
        Assert.Equal(UserStatus.Deactivated, pending.Status);
        Assert.Equal(2, _store.Saved.Count);
    }

    [Fact]
    public async Task One_superadmin_deactivates_another_while_another_superadmin_stays_active()
    {
        var root2 = Add("root2", GlobalRole.Superadmin);

        Assert.True((await Deactivate(_root, root2.Id.Value)).Succeeded);

        Assert.Equal(UserStatus.Deactivated, root2.Status);
    }

    // Escenario: fallo del proveedor al revocar Sesiones
    [Fact]
    public async Task If_the_provider_fails_to_revoke_the_deactivation_stands_the_failure_is_audited_and_events_still_go_out()
    {
        _provider.Fail = true;

        var result = await Deactivate(_root, _lucia.Id.Value);

        Assert.True(result.Succeeded);
        Assert.Equal(UserStatus.Deactivated, _lucia.Status);
        Assert.Single(_store.Saved);
        var failed = Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.SessionRevocationFailed);
        Assert.Equal(AuditOutcome.Failed, failed.Outcome);
        Assert.Equal(_lucia.Id.Value, failed.TargetId);
        Assert.Equal("user_deactivated", failed.Details["reason"]);
        var done = Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.UserDeactivated);
        Assert.False(done.Details.ContainsKey("revokedSessions"));
        Assert.Contains(new UserDeactivated(_lucia.Id.Value, _root.Id.Value), _events.Published);
    }

    // Escenario: desactivarse a uno mismo
    [Fact]
    public async Task An_admin_deactivating_themselves_is_cannot_deactivate_self_and_audited()
    {
        var result = await Deactivate(_admin, _admin.Id.Value);

        Assert.Equal(IdentityErrorCodes.CannotDeactivateSelf, result.ErrorCode);
        Assert.Equal(UserStatus.Active, _admin.Status);
        Assert.Equal(IdentityErrorCodes.CannotDeactivateSelf, Denied().Details["reason"]);
        AssertNothingChanged();
    }

    [Fact]
    public async Task The_only_superadmin_deactivating_themselves_is_cannot_deactivate_self_not_last_superadmin()
    {
        var result = await Deactivate(_root, _root.Id.Value);

        Assert.Equal(IdentityErrorCodes.CannotDeactivateSelf, result.ErrorCode);
        Assert.Equal(UserStatus.Active, _root.Status);
        AssertNothingChanged();
    }

    // Escenario: un admin desactiva a un admin
    [Fact]
    public async Task An_admin_deactivating_another_admin_is_user_not_manageable_and_audited()
    {
        var result = await Deactivate(_admin, _otherAdmin.Id.Value);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        var denied = Denied();
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal(_otherAdmin.Id.Value, denied.TargetId);
        Assert.Equal("user.deactivate", denied.Details["operation"]);
        Assert.Equal(UserStatus.Active, _otherAdmin.Status);
        AssertNothingChanged();
    }

    // Escenario: un user intenta desactivar (defensa en profundidad tras la política de la API)
    [Fact]
    public async Task A_plain_user_deactivating_is_insufficient_role_and_audited()
    {
        var result = await Deactivate(_diego, _lucia.Id.Value);

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, Denied().Details["reason"]);
        AssertNothingChanged();
    }

    [Fact]
    public async Task A_deactivated_actor_cannot_deactivate_anyone()
    {
        var formerAdmin = Add("exadmin", GlobalRole.Admin);
        formerAdmin.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.Equal(IdentityErrorCodes.InsufficientRole, (await Deactivate(formerAdmin, _lucia.Id.Value)).ErrorCode);
        AssertNothingChanged();
    }

    [Fact]
    public async Task An_unknown_user_is_user_not_found_and_an_already_deactivated_one_is_user_not_active()
    {
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Deactivate(_root, Guid.NewGuid())).ErrorCode);
        _lucia.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.Equal(IdentityErrorCodes.UserNotActive, (await Deactivate(_root, _lucia.Id.Value)).ErrorCode);
        AssertNothingChanged();
    }

    [Fact]
    public async Task A_concurrent_change_of_the_user_is_concurrent_update_and_nothing_is_revoked_nor_published()
    {
        _store.Conflict = true;

        var result = await Deactivate(_root, _lucia.Id.Value);

        Assert.Equal(IdentityErrorCodes.ConcurrentUpdate, result.ErrorCode);
        AssertNothingChanged();
    }

    // Escenario: reactivar
    [Fact]
    public async Task Reactivating_lucia_who_had_a_password_makes_her_active_and_unlocked_audits_and_publishes_without_touching_credentials()
    {
        for (var i = 0; i < User.LockoutThreshold; i++) _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _lucia.Deactivate(_root.Id, _clock.GetUtcNow());

        var result = await Reactivate(_admin, _lucia.Id.Value);

        Assert.True(result.Succeeded);
        Assert.Equal(UserStatus.Active, _lucia.Status);
        Assert.False(_lucia.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal(1, _users.Updates);
        Assert.Empty(_provider.Revocations);
        Assert.Empty(_store.Saved);
        var audited = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.UserReactivated, audited.Action);
        Assert.Equal(AuditPrincipal.User(_admin.Id.Value), audited.Principal);
        Assert.Equal(_lucia.Id.Value, audited.TargetId);
        Assert.Equal("active", audited.Details["status"]);
        Assert.Equal([new UserReactivated(_lucia.Id.Value)], _events.Published);
        Assert.Equal(["audit:" + IdentityAuditActions.UserReactivated, "event:UserReactivated"], _steps.Done);
    }

    [Fact]
    public async Task Reactivating_a_user_who_never_had_a_password_leaves_them_pending_activation()
    {
        var pending = Add("nuevo", GlobalRole.User, active: false, password: false);
        pending.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.True((await Reactivate(_root, pending.Id.Value)).Succeeded);

        Assert.Equal(UserStatus.PendingActivation, pending.Status);
        Assert.Equal("pendingactivation", Assert.Single(_audit.Records).Details["status"]);
    }

    [Fact]
    public async Task Reactivating_a_user_who_is_not_deactivated_is_user_not_deactivated()
    {
        var result = await Reactivate(_root, _lucia.Id.Value);

        Assert.Equal(IdentityErrorCodes.UserNotDeactivated, result.ErrorCode);
        Assert.Equal(0, _users.Updates);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task An_admin_reactivating_an_admin_is_user_not_manageable_and_a_plain_user_is_insufficient_role_both_audited()
    {
        _otherAdmin.Deactivate(_root.Id, _clock.GetUtcNow());
        _lucia.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.Equal(IdentityErrorCodes.UserNotManageable, (await Reactivate(_admin, _otherAdmin.Id.Value)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, (await Reactivate(_diego, _lucia.Id.Value)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Reactivate(_root, Guid.NewGuid())).ErrorCode);

        Assert.Equal(2, _audit.Records.Count(r => r.Action == IdentityAuditActions.AccessDenied));
        Assert.Equal(UserStatus.Deactivated, _otherAdmin.Status);
        Assert.Equal(UserStatus.Deactivated, _lucia.Status);
        Assert.Empty(_events.Published);
    }
}
