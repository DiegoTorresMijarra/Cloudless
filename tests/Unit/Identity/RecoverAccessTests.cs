using System.Text;
using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Recovery;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0040: <c>RecoverAccess</c> with fakes (ADR-0017, application layer): only superadmins, unlock, Invitation and audit.</summary>
public sealed class RecoverAccessTests
{
    private const string Old = "caballo grapa batería";
    private const string New = "tren azul montaña 42";

    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public List<UserCredential> Credentials { get; } = [];
        public List<Guid> Updates { get; } = [];

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => Task.FromResult(Users.Values.FirstOrDefault(u => u.NormalizedUserName == name));
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<User>>([.. Users.Values]);
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => Task.FromResult(Users.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));
        public Task AddAsync(User user, CancellationToken ct) { Users[user.Id.Value] = user; return Task.CompletedTask; }
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddAsync(user, ct);

        public Task UpdateAsync(User user, CancellationToken ct)
        {
            Updates.Add(user.Id.Value);
            return Task.CompletedTask;
        }

        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => Task.FromResult(Credentials.FirstOrDefault(c => c.UserId == userId));

        public async Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct)
        {
            await SavePasswordCredentialAsync(credential, ct);
            return true;
        }
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct)
        {
            if (!Credentials.Contains(credential)) Credentials.Add(credential);
            return Task.CompletedTask;
        }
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

    private sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new()
        {
            PublicUrls = ["https://nas.lan/", "https://nube.ejemplo.org"],
            InvitationLifetime = TimeSpan.FromHours(72),
        };
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string password) => "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHQ$" + Convert.ToBase64String(Encoding.UTF8.GetBytes(password)).TrimEnd('=');
        public PasswordVerification Verify(string password, string phc) => Hash(password) == phc ? PasswordVerification.Succeeded : PasswordVerification.Failed;
        public string DummyHash => Hash("dummy");
    }

    private sealed class NoCommon : ICommonPasswordList
    {
        public bool Contains(string normalizedPassword) => false;
    }

    private sealed class FakeProvider : IIdentityProvider
    {
        public List<SessionQuery> Revocations { get; } = [];

        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<SessionInfo>>([]);
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct) => Task.FromResult(true);

        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct)
        {
            Revocations.Add(query);
            return Task.FromResult(1);
        }

        public Task<OAuthClientDescriptor> RegisterClientAsync(OAuthClientRegistration registration, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdateClientAsync(ClientId clientId, OAuthClientUpdate update, CancellationToken ct) => throw new NotSupportedException();
        public Task DisableClientAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<ClientSecretRotation> RotateClientSecretAsync(ClientId clientId, string secret, CancellationToken ct) => throw new NotSupportedException();
        public Task MarkDisableAuditedAsync(ClientId clientId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<OAuthClientDescriptor>> ListClientsAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>The audit fake applies the same rule as the shipped log: no key that looks like a secret.</summary>
    private sealed class SanitizingAuditLog : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task RecordAsync(AuditRecord record, CancellationToken ct)
        {
            if (record.Details is not null)
                AuditDetailsSanitizer.EnsureNoSecrets(record.Details);
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeLockoutStore _lockout;
    private readonly FakeInvitations _invitations;
    private readonly FakeProvider _provider = new();
    private readonly FakeHasher _hasher = new();
    private readonly SanitizingAuditLog _audit = new();
    private readonly User _admin;
    private readonly User _lucia;

    public RecoverAccessTests()
    {
        _invitations = new FakeInvitations(_clock);
        _lockout = new FakeLockoutStore(id => _users.Users.GetValueOrDefault(id.Value));
        _admin = Add("admin", GlobalRole.Superadmin);
        _lucia = Add("lucia", GlobalRole.User);
    }

    private User Add(string name, GlobalRole role, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        if (active)
        {
            user.Activate(_clock.GetUtcNow());
            _users.Credentials.Add(UserCredential.CreatePassword(UserCredentialId.New(), user.Id, _hasher.Hash(Old), _clock.GetUtcNow()));
        }
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private void Lock(User user)
    {
        for (var i = 0; i < User.LockoutThreshold; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
    }

    private InvitationIssuer Issuer() => new(_invitations, new FakeSettings(), _clock);
    private RecoverAccess Recover() => new(_users, new AccountUnlock(_lockout), Issuer(), new FakeSettings(), _audit, _clock);
    private AcceptInvitation Accept() => new(_invitations, _users, _lockout, new PasswordPolicyValidator(new NoCommon()), _hasher, _provider, _audit, _clock);

    private static string TokenOf(InvitationLink link) => link.Url[(link.Url.IndexOf('#') + 1)..];

    private void AssertNothingChanged(User user, int? lockedCount = null)
    {
        Assert.Empty(_invitations.Stored);
        Assert.Empty(_audit.Records);
        Assert.Empty(_users.Updates);
        Assert.Empty(_lockout.Calls);
        if (lockedCount is not null) Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
    }

    // Escenario: recuperar al superadmin bloqueado
    [Fact]
    public async Task Recovering_the_locked_superadmin_unlocks_it_issues_a_reset_link_and_audits_recovery_used()
    {
        Lock(_admin);

        var result = await Recover().ExecuteAsync("admin", null, CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.StartsWith("https://nas.lan/invitation#", result.Link!.Url);
        Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromHours(72), result.Link.ExpiresAt);
        Assert.False(_admin.IsLockedOut(_clock.GetUtcNow()));
        Assert.Null(_admin.LockoutEndsAt);
        Assert.Equal(["unlock"], _lockout.Calls);

        var invitation = Assert.Single(_invitations.Stored);
        Assert.Equal(InvitationPurpose.PasswordReset, invitation.Purpose);
        Assert.Equal(_admin.Id, invitation.UserId);
        Assert.True(Equals(invitation.CreatedByUserId, null), "CreatedByUserId must be null"); // a recovery has no issuer (identity.md: IssuedByUserId null)

        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.RecoveryUsed, record.Action);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(_admin.Id.Value, record.TargetId);
        Assert.Equal("admin", record.Details!["userName"]);
        Assert.DoesNotContain(record.Details.Values, v => v.Contains(TokenOf(result.Link)));
    }

    [Fact]
    public async Task The_user_name_is_matched_like_a_login()
    {
        var result = await Recover().ExecuteAsync("ADMIN", null, CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
    }

    [Fact]
    public async Task Accepting_the_recovery_link_resets_the_password_regenerates_the_stamp_and_revokes_Pwa_and_OAuthClient_Sessions()
    {
        Lock(_admin);
        var stamp = _admin.SecurityStamp;
        var link = (await Recover().ExecuteAsync("admin", null, CancellationToken.None)).Link!;

        var accepted = await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None);

        Assert.True(accepted.Succeeded, accepted.ErrorCode);
        Assert.Equal(_hasher.Hash(New), _users.Credentials.Single(c => c.UserId == _admin.Id).Secret);
        Assert.NotEqual(stamp, _admin.SecurityStamp);
        var revoked = Assert.Single(_provider.Revocations);
        Assert.Equal(_admin.Id, revoked.UserId);
        Assert.Equal(new[] { SessionKind.Pwa, SessionKind.OAuthClient }, revoked.Kinds!);
    }

    [Fact]
    public async Task A_superadmin_without_a_password_credential_gets_a_link_that_sets_one()
    {
        // After a restore without credentials (identity.md 17.2) the superadmin is Active but has no UserCredential.
        _users.Credentials.RemoveAll(c => c.UserId == _admin.Id);

        var link = (await Recover().ExecuteAsync("admin", null, CancellationToken.None)).Link!;
        var accepted = await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None);

        Assert.True(accepted.Succeeded, accepted.ErrorCode);
        Assert.Equal(_hasher.Hash(New), _users.Credentials.Single(c => c.UserId == _admin.Id).Secret);
    }

    [Fact]
    public async Task A_recovery_invalidates_the_previous_reset_links_of_the_user()
    {
        var first = (await Recover().ExecuteAsync("admin", null, CancellationToken.None)).Link!;
        var second = (await Recover().ExecuteAsync("admin", null, CancellationToken.None)).Link!;

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, (await Accept().ExecuteAsync(TokenOf(first), New, null, CancellationToken.None)).ErrorCode);
        Assert.True((await Accept().ExecuteAsync(TokenOf(second), New, null, CancellationToken.None)).Succeeded);
    }

    // Escenario: la recuperación usa la operación común de desbloqueo
    [Fact]
    public void RecoverAccess_and_UnlockUser_unlock_through_the_same_AccountUnlock_operation()
    {
        static bool Needs<T>() => typeof(T).GetConstructors().Single().GetParameters().Any(p => p.ParameterType == typeof(AccountUnlock));

        Assert.True(Needs<UnlockUser>(), "UnlockUser does not unlock through AccountUnlock");
        Assert.True(Needs<RecoverAccess>(), "RecoverAccess does not unlock through AccountUnlock");
    }

    [Fact]
    public async Task AccountUnlock_ends_the_lockout_and_zeroes_the_counter_with_one_atomic_update_of_the_store()
    {
        Lock(_admin);
        _admin.RegisterFailedLogin(_clock.GetUtcNow() + TimeSpan.FromHours(1), TimeSpan.FromMinutes(15)); // a fresh failure after it expires

        await new AccountUnlock(_lockout).ExecuteAsync(_admin, CancellationToken.None);

        Assert.Null(_admin.LockoutEndsAt);
        Assert.Equal(0, _admin.FailedLoginCount);
        Assert.Equal(["unlock"], _lockout.Calls);
        Assert.Empty(_users.Updates); // no read-modify-write of the user: it cannot conflict with a concurrent failure (final review of E1)
    }

    // Escenario: usuario que no es superadmin
    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Admin)]
    public async Task A_user_that_is_not_superadmin_is_refused_and_nothing_changes(GlobalRole role)
    {
        var target = role == GlobalRole.User ? _lucia : Add("ana", GlobalRole.Admin);
        Lock(target);

        var result = await Recover().ExecuteAsync(target.UserName.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotSuperadmin, result.ErrorCode);
        Assert.Null(result.Link);
        AssertNothingChanged(target, lockedCount: 1);
    }

    // Escenario: usuario inexistente o desactivado
    [Theory]
    [InlineData("nadie")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("no válido con espacios y ñ¿")]
    public async Task An_unknown_or_invalid_user_name_is_user_not_found_and_nothing_changes(string? userName)
    {
        var result = await Recover().ExecuteAsync(userName, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotFound, result.ErrorCode);
        AssertNothingChanged(_admin);
    }

    [Fact]
    public async Task A_deactivated_superadmin_is_user_not_active_and_nothing_changes()
    {
        var other = Add("raiz", GlobalRole.Superadmin);
        Lock(other);
        other.Deactivate(_admin.Id, _clock.GetUtcNow());

        var result = await Recover().ExecuteAsync("raiz", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotActive, result.ErrorCode);
        AssertNothingChanged(other, lockedCount: 1);
    }

    [Fact]
    public async Task A_superadmin_still_pending_activation_is_user_not_active()
    {
        Add("pendiente", GlobalRole.Superadmin, active: false);

        var result = await Recover().ExecuteAsync("pendiente", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotActive, result.ErrorCode);
        AssertNothingChanged(_admin);
    }

    // Escenario: URL pública no configurada
    [Fact]
    public async Task A_public_url_that_is_not_configured_is_refused_and_nothing_changes()
    {
        Lock(_admin);

        var result = await Recover().ExecuteAsync("admin", "https://otra.ejemplo.org", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.PublicUrlNotConfigured, result.ErrorCode);
        AssertNothingChanged(_admin, lockedCount: 1);
    }

    [Theory]
    [InlineData("https://nube.ejemplo.org", "https://nube.ejemplo.org/invitation#")]
    [InlineData("https://nube.ejemplo.org/", "https://nube.ejemplo.org/invitation#")]
    [InlineData("HTTPS://NUBE.EJEMPLO.ORG", "https://nube.ejemplo.org/invitation#")]
    [InlineData("https://nas.lan", "https://nas.lan/invitation#")]
    public async Task A_configured_public_url_chooses_the_origin_of_the_link(string publicUrl, string expectedPrefix)
    {
        var result = await Recover().ExecuteAsync("admin", publicUrl, CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.StartsWith(expectedPrefix, result.Link!.Url);
    }

    [Fact]
    public async Task The_public_url_is_checked_before_the_user()
    {
        var result = await Recover().ExecuteAsync("lucia", "https://otra.ejemplo.org", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.PublicUrlNotConfigured, result.ErrorCode);
    }
}
