using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;
using ContractsRole = DeviceCloud.Identity.Contracts.GlobalRole;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0025: CreateUser, ReissueActivationInvitation, InspectInvitation, AcceptInvitation and CheckGlobalRole with fakes (ADR-0017, application layer).</summary>
public sealed class UserInvitationTests
{
    private const string Password = "caballo grapa batería";

    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public List<UserCredential> Credentials { get; } = [];
        public int Updates { get; private set; }

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => Task.FromResult(Users.Values.FirstOrDefault(u => u.NormalizedUserName == name));
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<User>>([.. Users.Values]);
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => Task.FromResult(Users.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));

        public Task AddAsync(User user, CancellationToken ct)
        {
            if (Users.Values.Any(u => u.NormalizedUserName == user.NormalizedUserName)) throw new IdentityDomainException(IdentityErrorCodes.UsernameTaken);
            Users[user.Id.Value] = user;
            return Task.CompletedTask;
        }

        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddAsync(user, ct);
        public Task UpdateAsync(User user, CancellationToken ct) { Updates++; return Task.CompletedTask; }
        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => Task.FromResult(Credentials.FirstOrDefault(c => c.UserId == userId));
        public Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct) => Task.FromResult(true);
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct) { Credentials.Add(credential); return Task.CompletedTask; }
    }

    private sealed class FakeInvitations(TimeProvider clock) : IInvitationRepository
    {
        public List<Invitation> Stored { get; } = [];

        public Task<Invitation?> FindActiveByTokenHashAsync(SecretHash hash, CancellationToken ct) =>
            Task.FromResult(Stored.FirstOrDefault(i => i.TokenHash == hash && i.IsValid(clock.GetUtcNow())));

        public Task AddAsync(Invitation invitation, CancellationToken ct)
        {
            foreach (var old in Stored.Where(i => i.UserId == invitation.UserId && i.Purpose == invitation.Purpose)) old.Invalidate(invitation.CreatedAt);
            Stored.Add(invitation);
            return Task.CompletedTask;
        }

        public Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct)
        {
            var invitation = Stored.Single(i => i.Id == id);
            if (!invitation.IsValid(at)) return Task.FromResult(false);
            invitation.Consume(at);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeEvents : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new() { PublicUrls = ["https://nube.example.org/"], InvitationLifetime = TimeSpan.FromHours(72) };
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string password) => "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHQ$" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password)).TrimEnd('=');
        public PasswordVerification Verify(string password, string phc) => PasswordVerification.Failed;
        public string DummyHash => Hash("dummy");
    }

    private sealed class NoProvider : IIdentityProvider
    {
        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => throw new NotSupportedException();
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class NoCommon : ICommonPasswordList
    {
        public bool Contains(string normalizedPassword) => false;
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeInvitations _invitations;
    private readonly FakeAuditLog _audit = new();
    private readonly User _superadmin;
    private readonly User _admin;
    private readonly User _plain;

    public UserInvitationTests()
    {
        _invitations = new FakeInvitations(_clock);
        _superadmin = AddUser("root", GlobalRole.Superadmin);
        _admin = AddUser("ana", GlobalRole.Admin);
        _plain = AddUser("pepe", GlobalRole.User);
    }

    private User AddUser(string name, GlobalRole role, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), name, role, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private InvitationIssuer Issuer() => new(_invitations, new FakeSettings(), _clock);
    private readonly FakeEvents _events = new();
    private CreateUser Create() => new(_users, Issuer(), _audit, _clock, _events);
    private ReissueActivationInvitation Reissue() => new(_users, Issuer(), _audit, _clock, _scope);
    private InspectInvitation Inspect() => new(_invitations, _users);
    private AcceptInvitation Accept() => new(_invitations, _users, new FakeLockoutStore(id => _users.Users.GetValueOrDefault(id.Value)), new PasswordPolicyValidator(new NoCommon()), new FakeHasher(), new NoProvider(), _audit, _clock);

    private static string TokenOf(InvitationLink link) => link.Url[(link.Url.IndexOf('#') + 1)..];

    // Issue 0080: reemitir la invitación solo a asignados
    [Fact]
    public async Task An_admin_reissuing_the_invitation_of_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        var created = await CreateAs(_superadmin);
        var target = created.User!.Id;
        _scope.Restrict();

        var result = await Reissue().ExecuteAsync(_admin.Id.Value, target, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Single(_invitations.Stored);
        var denied = Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.AccessDenied);
        Assert.Equal(target, denied.TargetId);
    }

    private Task<CreateUserResult> CreateAs(User actor, string name = "lucia", string role = "user") =>
        Create().ExecuteAsync(new CreateUserCommand(actor.Id.Value, name, "Lucía", role, "192.0.2.1"), CancellationToken.None);

    [Fact]
    public async Task The_superadmin_creates_a_pending_user_and_gets_a_link_with_a_256_bit_token_in_the_fragment()
    {
        var result = await CreateAs(_superadmin);

        Assert.True(result.Succeeded);
        Assert.Equal("user", result.User!.Role);
        Assert.Equal("pendingactivation", result.User.Status);
        var user = _users.Users[result.User.Id];
        Assert.Equal(UserStatus.PendingActivation, user.Status);
        Assert.StartsWith("https://nube.example.org/invitation#", result.Invitation!.Url); // canonical URL, no double slash
        Assert.Equal(43, TokenOf(result.Invitation).Length);
        Assert.Equal(_clock.GetUtcNow().AddHours(72), result.Invitation.ExpiresAt);
    }

    [Fact]
    public async Task The_server_keeps_only_the_hash_of_the_token()
    {
        var result = await CreateAs(_superadmin);

        var stored = Assert.Single(_invitations.Stored);
        Assert.Equal(InvitationPurpose.Activation, stored.Purpose);
        Assert.Equal(_superadmin.Id, stored.CreatedByUserId);
        Assert.DoesNotContain(TokenOf(result.Invitation!), stored.ToString());
        Assert.NotNull(await _invitations.FindActiveByTokenHashAsync(stored.TokenHash, CancellationToken.None));
    }

    [Fact]
    public async Task The_superadmin_may_create_any_role()
    {
        Assert.True((await CreateAs(_superadmin, "otro1", "admin")).Succeeded);
        Assert.True((await CreateAs(_superadmin, "otro2", "superadmin")).Succeeded);
    }

    // Escenario: UserCreated lleva quién lo creó / llega después del commit
    [Fact]
    public async Task CreateUser_publishes_UserCreated_with_the_id_the_role_and_the_creator()
    {
        var result = await CreateAs(_admin, "lucia", "user");

        var created = Assert.IsType<UserCreated>(Assert.Single(_events.Published));
        Assert.Equal(new UserCreated(result.User!.Id, ContractsRole.User, _admin.Id.Value), created);
    }

    // Escenario: no se publica si la transacción falla
    [Fact]
    public async Task A_CreateUser_that_fails_with_username_taken_publishes_nothing()
    {
        await CreateAs(_superadmin, "lucia");
        _events.Published.Clear();

        var again = await CreateAs(_superadmin, "lucia");

        Assert.Equal(IdentityErrorCodes.UsernameTaken, again.ErrorCode);
        Assert.Empty(_events.Published);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task An_admin_cannot_create_an_admin_or_a_superadmin_and_the_denial_is_audited(string role)
    {
        var result = await CreateAs(_admin, role: role);

        Assert.Equal(IdentityErrorCodes.RoleNotAssignable, result.ErrorCode);
        Assert.Equal(3, _users.Users.Count);
        var denied = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, denied.Action);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal(_admin.Id.Value, denied.Principal.Id);
    }

    [Fact]
    public async Task An_admin_creates_a_user()
    {
        Assert.True((await CreateAs(_admin)).Succeeded);
        Assert.Equal(_admin.Id, _users.Users.Values.Single(u => u.UserName.Value == "lucia").CreatedByUserId);
    }

    [Fact]
    public async Task A_user_cannot_create_users_and_the_denial_is_audited()
    {
        var result = await CreateAs(_plain);

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Assert.Equal(3, _users.Users.Count);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task An_unknown_actor_is_denied()
    {
        var result = await Create().ExecuteAsync(new CreateUserCommand(Guid.NewGuid(), "lucia", "Lucía", "user", null), CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
    }

    [Fact]
    public async Task A_name_already_used_ignoring_case_is_username_taken()
    {
        await CreateAs(_superadmin, "lucia");

        var result = await CreateAs(_superadmin, "Lucia");

        Assert.Equal(IdentityErrorCodes.UsernameTaken, result.ErrorCode);
        Assert.Single(_invitations.Stored);
    }

    [Theory]
    [InlineData("a", "Lucía", "user", IdentityErrorCodes.InvalidUserName)]
    [InlineData("lucia", "  ", "user", IdentityErrorCodes.InvalidDisplayName)]
    [InlineData("lucia", "Lucía", "root", IdentityErrorCodes.InvalidRole)]
    [InlineData("lucia", "Lucía", null, IdentityErrorCodes.InvalidRole)]
    public async Task Invalid_input_is_rejected_with_its_code_and_creates_nothing(string name, string display, string? role, string code)
    {
        var result = await Create().ExecuteAsync(new CreateUserCommand(_superadmin.Id.Value, name, display, role, null), CancellationToken.None);

        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(3, _users.Users.Count);
        Assert.Empty(_invitations.Stored);
    }

    [Fact]
    public async Task Creating_audits_user_created_and_invitation_issued_without_the_token()
    {
        var result = await CreateAs(_superadmin);

        Assert.Equal([IdentityAuditActions.UserCreated, IdentityAuditActions.InvitationIssued], _audit.Records.Select(r => r.Action));
        Assert.All(_audit.Records, r =>
        {
            Assert.Equal(_superadmin.Id.Value, r.Principal.Id);
            Assert.Equal(result.User!.Id, r.TargetId);
            Assert.Equal("192.0.2.1", r.SourceAddress);
            Assert.DoesNotContain(r.Details, d => d.Value.Contains(TokenOf(result.Invitation!)));
        });
    }

    [Fact]
    public async Task Inspect_returns_the_invited_person_data_for_a_valid_link()
    {
        var link = (await CreateAs(_superadmin)).Invitation!;

        var info = await Inspect().ExecuteAsync(TokenOf(link), CancellationToken.None);

        Assert.Equal(new InvitationInfo("lucia", "Lucía", "activation", link.ExpiresAt), info);
    }

    [Fact]
    public async Task Accept_activates_the_user_stores_a_hashed_password_and_audits()
    {
        var created = await CreateAs(_superadmin);
        _audit.Records.Clear();

        var result = await Accept().ExecuteAsync(TokenOf(created.Invitation!), Password, "192.0.2.9", CancellationToken.None);

        Assert.True(result.Succeeded);
        var user = _users.Users[created.User!.Id];
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(1, _users.Updates);
        Assert.StartsWith("$argon2id$", Assert.Single(_users.Credentials).Secret);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.InvitationAccepted, record.Action);
        Assert.Equal(user.Id.Value, record.Principal.Id);
        Assert.DoesNotContain(record.Details, d => d.Value.Contains("caballo") || d.Value.Contains(TokenOf(created.Invitation!)));
    }

    [Fact]
    public async Task A_link_used_twice_is_invalid_in_inspect_and_accept()
    {
        var token = TokenOf((await CreateAs(_superadmin)).Invitation!);
        await Accept().ExecuteAsync(token, Password, null, CancellationToken.None);

        Assert.Null(await Inspect().ExecuteAsync(token, CancellationToken.None));
        var again = await Accept().ExecuteAsync(token, Password, null, CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.InvitationInvalid, again.ErrorCode);
        Assert.Single(_users.Credentials);
    }

    [Fact]
    public async Task An_expired_link_is_invalid()
    {
        var token = TokenOf((await CreateAs(_superadmin)).Invitation!);
        _clock.Advance(TimeSpan.FromHours(72));

        Assert.Null(await Inspect().ExecuteAsync(token, CancellationToken.None));
        Assert.Equal(IdentityErrorCodes.InvitationInvalid, (await Accept().ExecuteAsync(token, Password, null, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_link_just_before_expiry_still_works()
    {
        var token = TokenOf((await CreateAs(_superadmin)).Invitation!);
        _clock.Advance(TimeSpan.FromHours(72) - TimeSpan.FromSeconds(1));

        Assert.NotNull(await Inspect().ExecuteAsync(token, CancellationToken.None));
    }

    [Fact]
    public async Task Reissuing_invalidates_the_previous_link_and_audits_the_new_one()
    {
        var created = await CreateAs(_superadmin);
        var oldToken = TokenOf(created.Invitation!);
        _audit.Records.Clear();

        var reissued = await Reissue().ExecuteAsync(_admin.Id.Value, created.User!.Id, "192.0.2.2", CancellationToken.None);

        Assert.True(reissued.Succeeded);
        Assert.Null(await Inspect().ExecuteAsync(oldToken, CancellationToken.None));
        Assert.Equal(IdentityErrorCodes.InvitationInvalid, (await Accept().ExecuteAsync(oldToken, Password, null, CancellationToken.None)).ErrorCode);
        Assert.NotNull(await Inspect().ExecuteAsync(TokenOf(reissued.Invitation!), CancellationToken.None));
        Assert.Equal(IdentityAuditActions.InvitationIssued, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Reissue_rules_not_found_not_pending_and_not_manageable()
    {
        var unknown = await Reissue().ExecuteAsync(_superadmin.Id.Value, Guid.NewGuid(), null, CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.UserNotFound, unknown.ErrorCode);

        var active = await Reissue().ExecuteAsync(_superadmin.Id.Value, _plain.Id.Value, null, CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.UserNotPending, active.ErrorCode);

        var pendingAdmin = AddUser("pend", GlobalRole.Admin, active: false);
        var denied = await Reissue().ExecuteAsync(_admin.Id.Value, pendingAdmin.Id.Value, null, CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, denied.ErrorCode);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);

        var byUser = await Reissue().ExecuteAsync(_plain.Id.Value, pendingAdmin.Id.Value, null, CancellationToken.None);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, byUser.ErrorCode);
    }

    [Fact]
    public async Task A_weak_password_does_not_burn_the_link()
    {
        var token = TokenOf((await CreateAs(_superadmin)).Invitation!);

        var weak = await Accept().ExecuteAsync(token, "corta", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.PasswordPolicyViolation, weak.ErrorCode);
        Assert.Contains(PasswordPolicyReasons.TooShort, weak.Reasons);
        Assert.True((await Accept().ExecuteAsync(token, Password, null, CancellationToken.None)).Succeeded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("inventado")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task An_invented_or_malformed_token_is_invalid(string? token)
    {
        Assert.Null(await Inspect().ExecuteAsync(token, CancellationToken.None));
        Assert.Equal(IdentityErrorCodes.InvitationInvalid, (await Accept().ExecuteAsync(token, Password, null, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_link_of_a_user_deactivated_in_the_meantime_is_invalid()
    {
        var created = await CreateAs(_superadmin);
        _users.Users[created.User!.Id].Deactivate(_superadmin.Id, _clock.GetUtcNow());

        Assert.Null(await Inspect().ExecuteAsync(TokenOf(created.Invitation!), CancellationToken.None));
    }

    [Theory]
    [InlineData(ContractsRole.User, ContractsRole.Admin, false)]
    [InlineData(ContractsRole.Admin, ContractsRole.Admin, true)]
    [InlineData(ContractsRole.Superadmin, ContractsRole.Admin, true)]
    [InlineData(ContractsRole.Admin, ContractsRole.Superadmin, false)]
    [InlineData(ContractsRole.Superadmin, ContractsRole.Superadmin, true)]
    public async Task The_role_policy_passes_or_denies_and_audits(ContractsRole actual, ContractsRole minimum, bool passes)
    {
        var principal = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), actual, null, Guid.NewGuid(), SessionKind.Pwa);

        var code = await new CheckGlobalRole(_audit, _clock).ExecuteAsync(principal, minimum, "user.create", "192.0.2.3", CancellationToken.None);

        Assert.Equal(passes, code is null);
        if (!passes)
        {
            Assert.Equal(IdentityErrorCodes.InsufficientRole, code);
            Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
        }
        else Assert.Empty(_audit.Records);
    }
}
