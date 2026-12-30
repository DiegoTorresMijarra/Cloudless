using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Invitations;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0027: ChangeOwnPassword, IssuePasswordReset, UnlockUser and the PasswordReset branch of AcceptInvitation with fakes (ADR-0017, application layer).</summary>
public sealed partial class PasswordManagementTests
{
    private const string Old = "caballo grapa batería";
    private const string New = "tren azul montaña 42";

    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public List<UserCredential> Credentials { get; } = [];

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct) => Task.FromResult(Users.Values.FirstOrDefault(u => u.NormalizedUserName == name));
        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => Task.FromResult<IReadOnlyList<User>>([.. Users.Values]);
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => Task.FromResult(Users.Values.Count(u => u.Role == role && u.Status == UserStatus.Active));
        public Task AddAsync(User user, CancellationToken ct) { Users[user.Id.Value] = user; return Task.CompletedTask; }
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => AddAsync(user, ct);
        public int Updates { get; private set; }
        public bool ConflictOnUpdate { get; set; }

        /// <summary>Barrier: runs once inside the next update, as a concurrent request that writes the row first, and that update conflicts.</summary>
        public Action? ConcurrentWriteBeforeNextUpdate { get; set; }

        public Task UpdateAsync(User user, CancellationToken ct)
        {
            Updates++;
            if (ConcurrentWriteBeforeNextUpdate is { } concurrent)
            {
                ConcurrentWriteBeforeNextUpdate = null;
                concurrent();
                throw new IdentityConcurrencyException("changed");
            }
            return ConflictOnUpdate ? throw new IdentityConcurrencyException("changed") : Task.CompletedTask;
        }
        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) => Task.FromResult(Credentials.FirstOrDefault(c => c.UserId == userId));

        public Action? AfterSecretReplaced { get; set; }

        public async Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct)
        {
            await SavePasswordCredentialAsync(credential, ct);
            AfterSecretReplaced?.Invoke();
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
            AfterAdd?.Invoke();
            return Task.CompletedTask;
        }

        public List<PasswordResetNotice> Notices { get; } = [];
        public Action? AfterAdd { get; set; }

        public Task<bool> TryConsumeAsync(InvitationId id, DateTimeOffset at, PasswordResetNotice? notice, CancellationToken ct)
        {
            var invitation = Stored.Single(i => i.Id == id);
            if (!invitation.IsValid(at)) return Task.FromResult(false);
            invitation.Consume(at);
            if (notice is not null) Notices.Add(notice);
            return Task.FromResult(true);
        }
    }

    private sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new() { PublicUrls = ["https://nube.example.org/"], InvitationLifetime = TimeSpan.FromHours(72) };
    }

    /// <summary>A reversible fake: the hash of a password is its base64, so verifying is comparing.</summary>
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

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeInvitations _invitations;
    private readonly FakeProvider _provider = new();
    private readonly FakeHasher _hasher = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeLockoutStore _lockout;
    private readonly User _root;
    private readonly User _admin;
    private readonly User _otherAdmin;
    private readonly User _lucia;

    public PasswordManagementTests()
    {
        _invitations = new FakeInvitations(_clock);
        _lockout = new FakeLockoutStore(id => _users.Users.GetValueOrDefault(id.Value));
        _root = Add("root", GlobalRole.Superadmin);
        _admin = Add("ana", GlobalRole.Admin);
        _otherAdmin = Add("berta", GlobalRole.Admin);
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

    private ChangeOwnPassword Change() => new(_users, _lockout, new PasswordPolicyValidator(new NoCommon()), _hasher, _provider, new FakeSettings(), _audit, _clock);
    private InvitationIssuer Issuer() => new(_invitations, new FakeSettings(), _clock);
    private IssuePasswordReset Reset() => new(_users, Issuer(), _audit, _clock, _scope);
    private UnlockUser Unlock() => new(_users, new AccountUnlock(_lockout), _audit, _clock, _scope);
    private AcceptInvitation Accept() => new(_invitations, _users, _lockout, new PasswordPolicyValidator(new NoCommon()), _hasher, _provider, _audit, _clock);

    private static string TokenOf(InvitationLink link) => link.Url[(link.Url.IndexOf('#') + 1)..];
    private string StoredPassword(User user) => _users.Credentials.Single(c => c.UserId == user.Id).Secret;
    private AuditRecord Audited(string action) => Assert.Single(_audit.Records, r => r.Action == action);

    // Issue 0080: reset y desbloqueo solo sobre asignados
    [Fact]
    public async Task An_admin_resetting_or_unlocking_a_non_assigned_user_is_403_user_not_manageable_and_audited_twice()
    {
        _scope.Restrict();
        Lock(_lucia);

        var reset = await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);
        var unlock = await Unlock().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, reset.ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, unlock.ErrorCode);
        Assert.Empty(_invitations.Stored);
        Assert.Empty(_lockout.Calls);
        Assert.All(_audit.Records.Where(r => r.Action == IdentityAuditActions.AccessDenied), r => Assert.Equal(_lucia.Id.Value, r.TargetId));
        Assert.Equal(2, _audit.Records.Count(r => r.Action == IdentityAuditActions.AccessDenied));
    }

    [Fact]
    public async Task An_admin_resetting_an_assigned_user_succeeds()
    {
        _scope.Restrict(_lucia.Id.Value);

        Assert.True((await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Succeeded);
    }

    // The write is committed: a caller that goes away then cannot leave the rest undone.
    [Fact]
    public async Task A_caller_cancelling_once_the_password_is_saved_does_not_leave_the_other_sessions_open()
    {
        using var gone = new CancellationTokenSource();
        _users.AfterSecretReplaced = gone.Cancel;

        ChangePasswordResult? result = null;

        Assert.Null(await Record.ExceptionAsync(async () => result = await Change().ExecuteAsync(_lucia.Id.Value, null, Old, New, "192.0.2.1", gone.Token)));


        Assert.True(result!.Succeeded);
        Assert.Single(_provider.Revocations);
        Audited(IdentityAuditActions.PasswordChanged);
    }

    [Fact]
    public async Task A_caller_cancelling_once_the_reset_link_is_stored_does_not_lose_its_audit()
    {
        using var gone = new CancellationTokenSource();
        _invitations.AfterAdd = gone.Cancel;

        ReissueInvitationResult? result = null;

        Assert.Null(await Record.ExceptionAsync(async () => result = await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, gone.Token)));


        Assert.True(result!.Succeeded);
        Audited(IdentityAuditActions.PasswordResetIssued);
    }

    private Task<ChangePasswordResult> ChangeAs(User user, string current, string next, Guid? session = null) =>
        Change().ExecuteAsync(user.Id.Value, session, current, next, "192.0.2.1", CancellationToken.None);

    private void Lock(User user)
    {
        for (var i = 0; i < User.LockoutThreshold; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
    }

    // Escenario: cambio de la propia contraseña
    [Fact]
    public async Task Changing_the_own_password_replaces_it_keeps_the_stamp_and_revokes_the_other_sessions()
    {
        var stamp = _lucia.SecurityStamp;
        var current = Guid.NewGuid();

        var result = await ChangeAs(_lucia, Old, New, current);

        Assert.True(result.Succeeded);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
        Assert.Equal(stamp, _lucia.SecurityStamp); // the stamp is not regenerated: the current Session stays valid
        var query = Assert.Single(_provider.Revocations);
        Assert.Equal(_lucia.Id, query.UserId);
        Assert.Equal(new[] { SessionKind.Pwa, SessionKind.OAuthClient }, query.Kinds!.OrderBy(k => k));
        Assert.Equal(new SessionId(current), query.ExceptSessionId);
        var record = Audited(IdentityAuditActions.PasswordChanged);
        Assert.Equal(AuditPrincipal.User(_lucia.Id.Value), record.Principal);
        Assert.Equal(_lucia.Id.Value, record.TargetId);
        Assert.DoesNotContain(record.Details!.Values, v => v.Contains(Old) || v.Contains(New));
    }

    // Escenario: falla la revocación de las demás Sesiones
    [Fact]
    public async Task A_failing_revocation_answers_session_revocation_failed_after_the_password_is_changed()
    {
        _provider.Fail = true;

        var result = await ChangeAs(_lucia, Old, New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.SessionRevocationFailed, result.ErrorCode);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
        Audited(IdentityAuditActions.SessionRevocationFailed);
        Audited(IdentityAuditActions.PasswordChanged);
    }

    // Escenario: contraseña actual incorrecta
    [Fact]
    public async Task A_wrong_current_password_counts_towards_the_lockout_and_changes_nothing()
    {
        var result = await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, result.ErrorCode);
        Assert.Equal(1, _lucia.FailedLoginCount);
        Assert.Equal(_hasher.Hash(Old), StoredPassword(_lucia));
        Assert.Empty(_provider.Revocations);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.PasswordChanged);
    }

    [Fact]
    public async Task Five_wrong_current_passwords_lock_the_account()
    {
        for (var i = 0; i < User.LockoutThreshold; i++)
            await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());

        Assert.True(_lucia.IsLockedOut(_clock.GetUtcNow()));
        Audited(IdentityAuditActions.UserLocked);
    }

    [Fact]
    public async Task A_locked_account_cannot_change_the_password_even_with_the_right_current_one()
    {
        Lock(_lucia);

        var result = await ChangeAs(_lucia, Old, New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, result.ErrorCode);
        Assert.Equal(_hasher.Hash(Old), StoredPassword(_lucia));
    }

    [Fact]
    public async Task A_correct_current_password_resets_the_failure_counter()
    {
        await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());

        await ChangeAs(_lucia, Old, New, Guid.NewGuid());

        Assert.Equal(0, _lucia.FailedLoginCount);
    }

    // Revisión final de E1, hallazgo 1: the failures are counted atomically and a conflict never swallows one.
    [Fact]
    public async Task A_wrong_current_password_is_counted_by_the_atomic_store_even_if_the_user_changed_meanwhile()
    {
        _users.ConflictOnUpdate = true;

        var result = await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, result.ErrorCode);
        Assert.Equal(["failed"], _lockout.Calls);
        Assert.Equal(0, _users.Updates);
        Assert.Equal(1, _lucia.FailedLoginCount);
    }

    [Fact]
    public async Task The_failure_that_locks_audits_it_once_and_one_that_finds_the_account_locked_does_not()
    {
        for (var i = 0; i < User.LockoutThreshold - 1; i++) _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());
        Assert.True(_lucia.IsLockedOut(_clock.GetUtcNow()));

        _lucia.Unlock();
        _lockout.BeforeNext = () => Lock(_lucia); // another request locked the account between the read and the count
        var late = await ChangeAs(_lucia, "no es esa contraseña", New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, late.ErrorCode);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.UserLocked);
    }

    [Fact]
    public async Task A_right_current_password_that_loses_against_a_concurrent_lockout_changes_nothing()
    {
        _lockout.BeforeNext = () => Lock(_lucia);

        var result = await ChangeAs(_lucia, Old, New, Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, result.ErrorCode);
        Assert.Equal(_hasher.Hash(Old), StoredPassword(_lucia));
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.PasswordChanged);
    }

    [Fact]
    public async Task A_right_current_password_resets_the_counter_through_the_store_without_rewriting_the_user()
    {
        _users.ConflictOnUpdate = true;

        var result = await ChangeAs(_lucia, Old, New, Guid.NewGuid());

        Assert.True(result.Succeeded);
        Assert.Equal(["succeeded"], _lockout.Calls);
        Assert.Equal(0, _users.Updates);
    }

    [Fact]
    public async Task Unlocking_goes_through_the_atomic_store_and_never_conflicts()
    {
        Lock(_lucia);
        _users.ConflictOnUpdate = true;

        var result = await Unlock().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(["unlock"], _lockout.Calls);
        Assert.Equal(0, _users.Updates);
        Assert.False(_lucia.IsLockedOut(_clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_new_password_that_breaks_the_policy_is_rejected_with_its_reasons_and_changes_nothing()
    {
        var result = await ChangeAs(_lucia, Old, "corta", Guid.NewGuid());

        Assert.Equal(IdentityErrorCodes.PasswordPolicyViolation, result.ErrorCode);
        Assert.Contains("too_short", result.Reasons);
        Assert.Equal(_hasher.Hash(Old), StoredPassword(_lucia));
        Assert.Empty(_provider.Revocations);
    }

    [Fact]
    public async Task An_unknown_user_gets_invalid_current_password()
    {
        var result = await Change().ExecuteAsync(Guid.NewGuid(), Guid.NewGuid(), Old, New, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvalidCurrentPassword, result.ErrorCode);
    }

    // Escenario: restablecimiento por un admin
    [Fact]
    public async Task An_admin_issues_a_reset_link_for_a_user_and_it_is_audited_without_the_token()
    {
        var result = await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.StartsWith("https://nube.example.org/invitation#", result.Invitation!.Url);
        var invitation = Assert.Single(_invitations.Stored);
        Assert.Equal(InvitationPurpose.PasswordReset, invitation.Purpose);
        Assert.Equal(_lucia.Id, invitation.UserId);
        var record = Audited(IdentityAuditActions.PasswordResetIssued);
        Assert.Equal(AuditPrincipal.User(_admin.Id.Value), record.Principal);
        Assert.Equal(_lucia.Id.Value, record.TargetId);
        Assert.DoesNotContain(record.Details!.Values, v => v.Contains(TokenOf(result.Invitation)));
    }

    [Fact]
    public async Task Accepting_the_reset_link_replaces_the_password_unlocks_regenerates_the_stamp_and_revokes_the_sessions()
    {
        Lock(_lucia);
        var stamp = _lucia.SecurityStamp;
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;

        var result = await Accept().ExecuteAsync(TokenOf(link), New, "192.0.2.5", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
        Assert.False(_lucia.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal(0, _lucia.FailedLoginCount);
        Assert.NotEqual(stamp, _lucia.SecurityStamp);
        var query = Assert.Single(_provider.Revocations);
        Assert.Equal(_lucia.Id, query.UserId);
        Assert.Equal(new[] { SessionKind.Pwa, SessionKind.OAuthClient }, query.Kinds!.OrderBy(k => k));
        Assert.Null(query.ExceptSessionId);
        Assert.Equal(UserStatus.Active, _lucia.Status);
        Audited(IdentityAuditActions.InvitationAccepted);
        Audited(IdentityAuditActions.PasswordChanged);
    }

    [Fact]
    public async Task A_failed_login_that_slips_in_between_the_consumption_and_the_update_does_not_break_the_reset()
    {
        Lock(_lucia);
        var stamp = _lucia.SecurityStamp;
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        // A wrong password for lucía is counted after the Invitation is consumed and before the user is saved: the row changed.
        _users.ConcurrentWriteBeforeNextUpdate = () => _lucia.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        AcceptInvitationResult? result = null;
        var error = await Record.ExceptionAsync(async () => result = await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None));

        Assert.Null(error);
        Assert.True(result!.Succeeded);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
        Assert.False(_lucia.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal(0, _lucia.FailedLoginCount);
        Assert.NotEqual(stamp, _lucia.SecurityStamp);
        Assert.Single(_provider.Revocations);
        Audited(IdentityAuditActions.InvitationAccepted);
        Audited(IdentityAuditActions.PasswordChanged);
    }

    [Fact]
    public async Task A_reset_link_works_once()
    {
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None);

        var second = await Accept().ExecuteAsync(TokenOf(link), "otra contraseña larga 77", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, second.ErrorCode);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
    }

    [Fact]
    public async Task A_weak_password_does_not_burn_the_reset_link_nor_change_anything()
    {
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;

        var weak = await Accept().ExecuteAsync(TokenOf(link), "corta", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.PasswordPolicyViolation, weak.ErrorCode);
        Assert.Equal(_hasher.Hash(Old), StoredPassword(_lucia));
        Assert.Empty(_provider.Revocations);
        Assert.True((await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None)).Succeeded);
    }

    [Fact]
    public async Task A_failing_revocation_on_reset_does_not_undo_it_and_is_audited()
    {
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        _provider.Fail = true;

        var result = await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None); // the new stamp already invalidates the Sessions

        Assert.True(result.Succeeded);
        Assert.Equal(_hasher.Hash(New), StoredPassword(_lucia));
        Audited(IdentityAuditActions.SessionRevocationFailed);
    }

    [Fact]
    public async Task A_reset_link_of_a_user_deactivated_afterwards_is_invalid()
    {
        var link = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        _lucia.Deactivate(_root.Id, _clock.GetUtcNow());

        var result = await Accept().ExecuteAsync(TokenOf(link), New, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, result.ErrorCode);
    }

    // Escenario: un admin intenta restablecer a otro admin
    [Fact]
    public async Task An_admin_cannot_issue_a_reset_for_another_admin_and_it_is_audited_as_denied()
    {
        var result = await Reset().ExecuteAsync(_admin.Id.Value, _otherAdmin.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Empty(_invitations.Stored);
        var denied = Audited(IdentityAuditActions.AccessDenied);
        Assert.Equal("user_not_manageable", denied.Details!["reason"]);
        Assert.Equal("password.reset", denied.Details["operation"]);
    }

    [Fact]
    public async Task The_superadmin_issues_a_reset_for_an_admin()
    {
        Assert.True((await Reset().ExecuteAsync(_root.Id.Value, _admin.Id.Value, null, CancellationToken.None)).Succeeded);
    }

    [Fact]
    public async Task A_plain_user_cannot_issue_a_reset()
    {
        var result = await Reset().ExecuteAsync(_lucia.Id.Value, _lucia.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Audited(IdentityAuditActions.AccessDenied);
    }

    [Fact]
    public async Task A_reset_needs_an_Active_target_and_an_existing_one()
    {
        var pending = Add("nuevo", GlobalRole.User, active: false);

        Assert.Equal(IdentityErrorCodes.UserNotActive, (await Reset().ExecuteAsync(_admin.Id.Value, pending.Id.Value, null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Reset().ExecuteAsync(_admin.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
    }

    [Fact]
    public async Task A_second_reset_link_invalidates_the_first()
    {
        var first = (await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None)).Invitation!;
        await Reset().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvitationInvalid, (await Accept().ExecuteAsync(TokenOf(first), New, null, CancellationToken.None)).ErrorCode);
    }

    // Escenario: desbloqueo
    [Fact]
    public async Task An_admin_unlocks_a_locked_user_and_the_counter_goes_back_to_zero()
    {
        Lock(_lucia);

        var result = await Unlock().ExecuteAsync(_admin.Id.Value, _lucia.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.False(_lucia.IsLockedOut(_clock.GetUtcNow()));
        Assert.Null(_lucia.LockoutEndsAt);
        Assert.Equal(0, _lucia.FailedLoginCount);
        var record = Audited(IdentityAuditActions.UserUnlocked);
        Assert.Equal(AuditPrincipal.User(_admin.Id.Value), record.Principal);
        Assert.Equal(_lucia.Id.Value, record.TargetId);
    }

    [Fact]
    public async Task An_admin_cannot_unlock_another_admin()
    {
        Lock(_otherAdmin);

        var result = await Unlock().ExecuteAsync(_admin.Id.Value, _otherAdmin.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.True(_otherAdmin.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal("user.unlock", Audited(IdentityAuditActions.AccessDenied).Details!["operation"]);
    }

    // Escenario: un user intenta desbloquear
    [Fact]
    public async Task A_plain_user_cannot_unlock()
    {
        var result = await Unlock().ExecuteAsync(_lucia.Id.Value, _admin.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InsufficientRole, result.ErrorCode);
        Audited(IdentityAuditActions.AccessDenied);
    }

    [Fact]
    public async Task Unlocking_an_unknown_user_is_user_not_found_and_the_superadmin_may_unlock_an_admin()
    {
        Assert.Equal(IdentityErrorCodes.UserNotFound, (await Unlock().ExecuteAsync(_admin.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
        Lock(_admin);
        Assert.True((await Unlock().ExecuteAsync(_root.Id.Value, _admin.Id.Value, null, CancellationToken.None)).Succeeded);
    }
}
