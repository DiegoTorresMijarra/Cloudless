using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0026: ListUsers, GetUser, UpdateUserProfile and ChangeUserRole with fakes (ADR-0017, application layer).</summary>
public sealed class UserManagementTests
{
    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public int Updates { get; private set; }
        public Exception? FailUpdateWith { get; set; }
        public UserQuery? LastQuery { get; private set; }

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => Task.FromResult(Users.Values.FirstOrDefault(u => u.NormalizedUserName == name));

        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct)
        {
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<User>>([.. Users.Values]);
        }

        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => Task.FromResult(Users.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));
        public Task AddAsync(User user, CancellationToken ct) { Users[user.Id.Value] = user; return Task.CompletedTask; }
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddAsync(user, ct);

        public Action? AfterUpdate { get; set; }

        public Task UpdateAsync(User user, CancellationToken ct)
        {
            if (FailUpdateWith is { } e) throw e;
            Updates++;
            AfterUpdate?.Invoke();
            return Task.CompletedTask;
        }

        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => Task.FromResult<UserCredential?>(null);
        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => Task.FromResult(true);
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeDevices : IDeviceRepository
    {
        public Task<Device?> GetAsync(DeviceId id, CancellationToken ct) => Task.FromResult<Device?>(null);
        public Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct) => Task.FromResult<IReadOnlyList<Device>>([]);
        public Task AddAsync(Device device, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateAsync(Device device, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> TrySetCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryRelinkAsync(DeviceId id, SessionId session, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeTokens : ITokenStore
    {
        public Task AddAsync(Token token, CancellationToken ct) => Task.CompletedTask;
        public Task<Token?> FindByIdAsync(TokenId id, CancellationToken ct) => Task.FromResult<Token?>(null);
        public Task<Token?> FindByPrefixAsync(TokenPrefix prefix, CancellationToken ct) => Task.FromResult<Token?>(null);
        public Task<IReadOnlyList<Token>> ListAsync(TokenQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<Token>>([]);
        public Task UpdateAsync(Token token, CancellationToken ct) => Task.CompletedTask;
        public Task<int> RevokeAllByOwnerAsync(UserId owner, DateTimeOffset at, UserId revokedBy, CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class FakeProvider : IIdentityProvider
    {
        public List<SessionQuery> Revocations { get; } = [];
        public bool Fail { get; set; }

        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<SessionInfo>>([]);
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => Task.FromResult(true);

        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Fail) throw new InvalidOperationException("provider down");
            Revocations.Add(query);
            return Task.FromResult(2);
        }

        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => throw new NotSupportedException();
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeEvents : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Published.Add(@event); return Task.CompletedTask; }
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeProvider _provider = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAuditLog _audit = new();
    private readonly User _root;
    private readonly User _admin;
    private readonly User _otherAdmin;
    private readonly User _lucia;

    public UserManagementTests()
    {
        _root = Add("root", GlobalRole.Superadmin);
        _admin = Add("ana", GlobalRole.Admin);
        _otherAdmin = Add("berta", GlobalRole.Admin);
        _lucia = Add("lucia", GlobalRole.User);
    }

    private User Add(string name, GlobalRole role, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private ChangeUserRole ChangeRole() => new(_users, _provider, _events, _audit, _clock);

    [Fact]
    public async Task A_caller_cancelling_once_the_new_role_is_saved_does_not_leave_sessions_audit_or_event_undone()
    {
        using var gone = new CancellationTokenSource();
        _users.AfterUpdate = gone.Cancel;

        UserCommandResult? result = null;

        Assert.Null(await Record.ExceptionAsync(async () => result = await ChangeRole().ExecuteAsync(_root.Id.Value, _lucia.Id.Value, "admin", null, gone.Token)));


        Assert.Null(result!.ErrorCode);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.UserRoleChanged);
        Assert.Single(_events.Published);
    }
    private UpdateUserProfile Update() => new(_users, _audit, _clock, _scope);
    private ListUsers List() => new(_users, _audit, _clock, _scope);
    private GetUser Get() => new(_users, new FakeDevices(), new FakeTokens(), _audit, _clock, _scope);

    private Task<UserCommandResult> Promote(User actor, User target, string role) =>
        ChangeRole().ExecuteAsync(actor.Id.Value, target.Id.Value, role, "192.0.2.1", CancellationToken.None);

    private AuditRecord Denied() => Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.AccessDenied);

    // Issue 0080: el admin solo gestiona a sus asignados (IAdministrationScope)
    [Fact]
    public async Task An_admin_lists_only_the_users_assigned_to_it_and_the_superadmin_lists_them_all()
    {
        var other = Add("nuria", GlobalRole.User);
        _scope.Restrict(_lucia.Id.Value);

        var asAdmin = await List().ExecuteAsync(_admin.Id.Value, new ListUsersFilter(), null, CancellationToken.None);
        var asRoot = await List().ExecuteAsync(_root.Id.Value, new ListUsersFilter(), null, CancellationToken.None);

        Assert.Equal(["lucia"], asAdmin.Users!.Select(u => u.UserName));
        Assert.DoesNotContain(asAdmin.Users!, u => u.Id == other.Id.Value);
        Assert.Equal(5, asRoot.Users!.Count);
    }

    [Fact]
    public async Task An_admin_reading_or_editing_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        _scope.Restrict();

        var get = await Get().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, get.ErrorCode);
        Assert.Null(get.User);
        Assert.Equal(_lucia.Id.Value, Denied().TargetId);
        Assert.Equal(AuditOutcome.Denied, Denied().Outcome);
        var update = await Update().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "Otro nombre", "192.0.2.1", CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, update.ErrorCode);
        Assert.Equal("Persona lucia", _lucia.DisplayName);
    }

    [Fact]
    public async Task An_admin_reading_an_assigned_user_succeeds_and_the_superadmin_never_asks_the_scope()
    {
        _scope.Restrict(_lucia.Id.Value);

        Assert.True((await Get().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Succeeded);
        Assert.True((await Get().ExecuteAsync(_root.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Succeeded);
        Assert.Equal([_lucia.Id.Value], _scope.Asked);
    }

    // Escenario: el superadmin promueve a admin
    [Fact]
    public async Task The_superadmin_promotes_lucia_regenerating_the_stamp_revoking_pwa_and_oauth_sessions_publishing_and_auditing()
    {
        var stamp = _lucia.SecurityStamp;

        var result = await Promote(_root, _lucia, "admin");

        Assert.True(result.Succeeded);
        Assert.Equal(GlobalRole.Admin, _lucia.Role);
        Assert.NotEqual(stamp, _lucia.SecurityStamp);
        Assert.Equal(1, _users.Updates);
        var revocation = Assert.Single(_provider.Revocations);
        Assert.Equal(_lucia.Id, revocation.UserId);
        Assert.Equivalent(new[] { SessionKind.Pwa, SessionKind.OAuthClient }, revocation.Kinds); // Devices and Tokens stay
        var published = Assert.IsType<UserRoleChanged>(Assert.Single(_events.Published));
        Assert.Equal((_lucia.Id.Value, ContractsRole.User, ContractsRole.Admin, _root.Id.Value), (published.UserId, published.OldRole, published.NewRole, published.ChangedBy));
        var audit = Assert.Single(_audit.Records, r => r.Action == "identity.user.role_changed");
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal(_lucia.Id.Value, audit.TargetId);
        Assert.Equal("user", audit.Details["oldRole"]);
        Assert.Equal("admin", audit.Details["newRole"]);
    }

    [Fact]
    public async Task Promoting_to_superadmin_is_allowed_for_a_superadmin()
    {
        Assert.True((await Promote(_root, _lucia, "superadmin")).Succeeded);
        Assert.Equal(GlobalRole.Superadmin, _lucia.Role);
    }

    [Fact]
    public async Task Assigning_the_role_the_user_already_has_changes_nothing_and_publishes_nothing()
    {
        var stamp = _lucia.SecurityStamp;

        var result = await Promote(_root, _lucia, "user");

        Assert.True(result.Succeeded);
        Assert.Equal(stamp, _lucia.SecurityStamp);
        Assert.Empty(_events.Published);
        Assert.Empty(_provider.Revocations);
        Assert.DoesNotContain(_audit.Records, r => r.Action == "identity.user.role_changed");
    }

    [Fact]
    public async Task A_failing_session_revocation_does_not_undo_the_change_and_is_audited()
    {
        _provider.Fail = true;

        var result = await Promote(_root, _lucia, "admin");

        Assert.True(result.Succeeded); // the new stamp already invalidates the Sessions
        Assert.Equal(GlobalRole.Admin, _lucia.Role);
        Assert.Contains(_audit.Records, r => r.Action == IdentityAuditActions.SessionRevocationFailed);
        Assert.Single(_events.Published);
    }

    // Escenario: un admin intenta cambiar un rol
    [Theory]
    [InlineData("admin")]
    [InlineData("user")]
    public async Task An_admin_or_user_changing_a_role_is_403_insufficient_role_and_audited(string actorRole)
    {
        var actor = actorRole == "admin" ? _admin : _lucia;
        var stamp = _otherAdmin.SecurityStamp;

        var result = await Promote(actor, _otherAdmin, "user");

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Assert.Equal(GlobalRole.Admin, _otherAdmin.Role);
        Assert.Equal(stamp, _otherAdmin.SecurityStamp);
        Assert.Equal(AuditOutcome.Denied, Denied().Outcome);
        Assert.Empty(_events.Published);
    }

    // Escenario: cambiarse el propio rol
    [Fact]
    public async Task A_lone_superadmin_demoting_themselves_is_cannot_change_own_role_and_stays_superadmin()
    {
        var result = await Promote(_root, _root, "admin");

        Assert.Equal(IdentityErrorCodes.CannotChangeOwnRole, result.ErrorCode); // the self-rules are evaluated before last_superadmin
        Assert.Equal(GlobalRole.Superadmin, _root.Role);
    }

    [Fact]
    public async Task One_of_several_superadmins_changing_their_own_role_is_409_cannot_change_own_role()
    {
        Add("root2", GlobalRole.Superadmin);

        var result = await Promote(_root, _root, "user");

        Assert.Equal(IdentityErrorCodes.CannotChangeOwnRole, result.ErrorCode);
        Assert.Equal(GlobalRole.Superadmin, _root.Role);
        Assert.Equal(0, _users.Updates);
    }

    [Fact]
    public async Task A_deactivated_superadmin_does_not_count_so_the_only_active_one_is_protected()
    {
        var gone = Add("old", GlobalRole.Superadmin);
        gone.Deactivate(_root.Id, _clock.GetUtcNow());
        var second = Add("root2", GlobalRole.Superadmin);
        second.Deactivate(_root.Id, _clock.GetUtcNow());

        // The target is the only Active superadmin besides the actor? Here the actor is the only one: nobody else can be demoted.
        Assert.Equal(1, await _users.CountActiveByRoleAsync(GlobalRole.Superadmin, CancellationToken.None));
        Assert.Equal(IdentityErrorCodes.CannotChangeOwnRole, (await Promote(_root, _root, "admin")).ErrorCode);
    }

    [Fact]
    public async Task Demoting_another_superadmin_is_allowed_while_the_actor_stays()
    {
        var other = Add("root2", GlobalRole.Superadmin);

        Assert.True((await Promote(_root, other, "admin")).Succeeded);
        Assert.Equal(1, await _users.CountActiveByRoleAsync(GlobalRole.Superadmin, CancellationToken.None));
    }

    [Fact]
    public async Task Invalid_role_unknown_target_and_concurrent_update_have_their_codes()
    {
        Assert.Equal(IdentityErrorCodes.InvalidRole, (await Promote(_root, _lucia, "dios")).ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotFound,
            (await ChangeRole().ExecuteAsync(_root.Id.Value, Guid.NewGuid(), "admin", null, CancellationToken.None)).ErrorCode);
        _users.FailUpdateWith = new IdentityConcurrencyException("x");
        Assert.Equal(IdentityErrorCodes.ConcurrentUpdate, (await Promote(_root, _lucia, "admin")).ErrorCode);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task An_inactive_or_unknown_actor_is_denied_insufficient_role()
    {
        var gone = Add("gone", GlobalRole.Superadmin);
        gone.Deactivate(_root.Id, _clock.GetUtcNow());

        Assert.Equal(IdentityErrorCodes.InsufficientRole, (await Promote(gone, _lucia, "admin")).ErrorCode);
        Assert.Equal(IdentityErrorCodes.InsufficientRole,
            (await ChangeRole().ExecuteAsync(Guid.NewGuid(), _lucia.Id.Value, "admin", null, CancellationToken.None)).ErrorCode);
        Assert.Equal(GlobalRole.User, _lucia.Role);
    }

    // Escenario: un admin edita a un admin
    [Fact]
    public async Task An_admin_editing_another_admin_is_403_user_not_manageable_and_audited()
    {
        var result = await Update().ExecuteAsync(_admin.Id.Value, _otherAdmin.Id.Value, "Otro nombre", "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Equal("Persona berta", _otherAdmin.DisplayName);
        Assert.Equal(AuditOutcome.Denied, Denied().Outcome);
        Assert.Equal(0, _users.Updates);
    }

    [Fact]
    public async Task An_admin_edits_a_user_a_superadmin_edits_anyone_and_everyone_edits_themselves()
    {
        Assert.True((await Update().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "  Lucía G.  ", null, CancellationToken.None)).Succeeded);
        Assert.Equal("Lucía G.", _lucia.DisplayName);
        Assert.True((await Update().ExecuteAsync(_root.Id.Value, _admin.Id.Value, "Ana R.", null, CancellationToken.None)).Succeeded);
        Assert.True((await Update().ExecuteAsync(_lucia.Id.Value, _lucia.Id.Value, "Lucía", null, CancellationToken.None)).Succeeded);
        Assert.True((await Update().ExecuteAsync(_admin.Id.Value, _admin.Id.Value, "Ana", null, CancellationToken.None)).Succeeded);
        Assert.Equal(4, _users.Updates);
    }

    [Fact]
    public async Task A_user_editing_someone_else_is_403_user_not_manageable()
    {
        var result = await Update().ExecuteAsync(_lucia.Id.Value, _admin.Id.Value, "Hackeada", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Equal(AuditOutcome.Denied, Denied().Outcome);
    }

    [Fact]
    public async Task Editing_needs_a_valid_name_and_an_existing_user()
    {
        Assert.Equal(IdentityErrorCodes.InvalidDisplayName, (await Update().ExecuteAsync(_root.Id.Value, _lucia.Id.Value, "  ", null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.InvalidDisplayName, (await Update().ExecuteAsync(_root.Id.Value, _lucia.Id.Value, null, null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Update().ExecuteAsync(_root.Id.Value, Guid.NewGuid(), "x", null, CancellationToken.None)).ErrorCode);
        Assert.Equal("Persona lucia", _lucia.DisplayName);
    }

    // Escenarios: listados
    [Fact]
    public async Task A_user_listing_users_is_403_insufficient_role_and_audited()
    {
        var result = await List().ExecuteAsync(_lucia.Id.Value, new ListUsersFilter(), "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Assert.Null(result.Users);
        Assert.Equal(AuditOutcome.Denied, Denied().Outcome);
    }

    [Fact]
    public async Task The_superadmin_lists_every_user_with_role_and_status_and_the_filters_reach_the_repository()
    {
        var all = await List().ExecuteAsync(_root.Id.Value, new ListUsersFilter(), null, CancellationToken.None);
        Assert.True(all.Succeeded);
        Assert.Equal(4, all.Users!.Count);
        Assert.Contains(all.Users, u => u.UserName == "root" && u.Role == "superadmin" && u.Status == "active");

        await List().ExecuteAsync(_admin.Id.Value, new ListUsersFilter("Admin", "active", "ana"), null, CancellationToken.None);
        Assert.Equal(new UserQuery(GlobalRole.Admin, UserStatus.Active, 0, _users.LastQuery!.Take, "ana"), _users.LastQuery);
    }

    [Fact]
    public async Task A_filter_with_an_unknown_role_or_status_is_a_400()
    {
        Assert.Equal(IdentityErrorCodes.InvalidRole, (await List().ExecuteAsync(_root.Id.Value, new ListUsersFilter(Role: "x"), null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.InvalidStatus, (await List().ExecuteAsync(_root.Id.Value, new ListUsersFilter(Status: "7"), null, CancellationToken.None)).ErrorCode);
    }

    // Issue 0036: la lista muestra el indicador de bloqueo, calculado con el reloj (LockoutEndsAt > now)
    [Fact]
    public async Task The_listing_marks_a_user_whose_lockout_is_in_force_as_locked()
    {
        for (var i = 0; i < User.LockoutThreshold; i++) _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var result = await List().ExecuteAsync(_root.Id.Value, new ListUsersFilter(), null, CancellationToken.None);

        Assert.True(result.Users!.Single(u => u.UserName == "lucia").Locked);
        Assert.False(result.Users!.Single(u => u.UserName == "ana").Locked);
    }

    [Fact]
    public async Task The_listing_does_not_mark_a_user_whose_lockout_has_expired()
    {
        for (var i = 0; i < User.LockoutThreshold; i++) _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(15));

        _scope.Restrict(_lucia.Id.Value);
        var result = await List().ExecuteAsync(_admin.Id.Value, new ListUsersFilter(), null, CancellationToken.None);

        Assert.False(result.Users!.Single(u => u.UserName == "lucia").Locked);
    }

    [Fact]
    public async Task The_listing_does_not_mark_a_user_without_lockout()
    {
        _scope.Restrict(_lucia.Id.Value);
        var result = await List().ExecuteAsync(_admin.Id.Value, new ListUsersFilter(), null, CancellationToken.None);

        Assert.All(result.Users!, u => Assert.False(u.Locked));
    }

    [Fact]
    public async Task GetUser_returns_the_detail_with_lock_state_and_counts_for_an_admin_and_denies_a_user()
    {
        for (var i = 0; i < User.LockoutThreshold; i++) _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var detail = await Get().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None);

        Assert.True(detail.Succeeded);
        Assert.Equal("lucia", detail.User!.UserName);
        Assert.True(detail.User.Locked);
        Assert.Equal(_clock.GetUtcNow().AddMinutes(15), detail.User.LockoutEndsAt);
        Assert.Equal((0, 0), (detail.User.ActiveDevices, detail.User.ActiveTokens));
        Assert.Equal(IdentityErrorCodes.InsufficientRole, (await Get().ExecuteAsync(_lucia.Id.Value, _admin.Id.Value, null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Get().ExecuteAsync(_admin.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
    }
}
