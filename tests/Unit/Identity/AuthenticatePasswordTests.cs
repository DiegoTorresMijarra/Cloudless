using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0023: <c>AuthenticatePassword</c> and the session validation behind <c>IIdentityGrantService</c> (ADR-0017, application layer).</summary>
public sealed class AuthenticatePasswordTests
{
    private const string Password = "caballo grapa batería";
    private const string Address = "192.0.2.10";
    private static readonly ClientId Pwa = new("devicecloud-pwa");

    internal sealed class FakeUsers : IUserRepository
    {
        public User? User { get; set; }
        public UserCredential? Credential { get; set; }
        public int Lookups { get; private set; }
        public int Updates { get; private set; }
        public bool FailNextUpdateWithConcurrency { get; set; }

        public Task<User?> FindByUserNameAsync(NormalizedUserName name, CancellationToken ct)
        {
            Lookups++;
            return Task.FromResult(User is not null && User.NormalizedUserName == name ? User : null);
        }

        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(User is not null && User.Id == id ? User : null);

        public Task<UserCredential?> GetPasswordCredentialAsync(UserId userId, CancellationToken ct) =>
            Task.FromResult(Credential is not null && Credential.UserId == userId ? Credential : null);

        public Task UpdateAsync(User user, CancellationToken ct)
        {
            Updates++;
            if (!FailNextUpdateWithConcurrency) return Task.CompletedTask;
            FailNextUpdateWithConcurrency = false;
            throw new IdentityConcurrencyException("stale");
        }

        public async Task<bool> TryReplacePasswordSecretAsync(UserCredential credential, string expectedSecret, CancellationToken ct)
        {
            await SavePasswordCredentialAsync(credential, ct);
            return true;
        }
        public Task SavePasswordCredentialAsync(UserCredential credential, CancellationToken ct)
        {
            Credential = credential;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<User>> ListAsync(UserQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountActiveByRoleAsync(GlobalRole role, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User user, UserCredential password, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>"Hashes" as prefix + password; <see cref="RehashNeeded"/> simulates parameters older than the current ones.</summary>
    internal sealed class FakeHasher : IPasswordHasher
    {
        public bool RehashNeeded { get; set; }
        public List<string> Verified { get; } = [];

        private int _counter;
        private const string Prefix = "$argon2id$v=19$m=1024,t=1,p=1$c2FsdA$";

        public string Hash(string password) => Prefix + password + "#" + ++_counter;

        public PasswordVerification Verify(string password, string phc)
        {
            Verified.Add(phc);
            if (!phc.StartsWith(Prefix + password + "#", StringComparison.Ordinal)) return PasswordVerification.Failed;
            return RehashNeeded ? PasswordVerification.SucceededRehashNeeded : PasswordVerification.Succeeded;
        }

        public string DummyHash => "$argon2id$v=19$m=1024,t=1,p=1$c2FsdA$dummy-nobody-knows";
    }

    internal sealed class FixedSettings(IdentitySettingsSnapshot snapshot) : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = snapshot;
    }

    private readonly FakeUsers _users = new();
    private readonly FakeLockoutStore _lockout;
    private readonly FakeHasher _hasher = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));

    public AuthenticatePasswordTests() => _lockout = new FakeLockoutStore(id => _users.User is { } u && u.Id == id ? u : null);

    private AuthenticatePassword Sut() => new(_users, _lockout, _hasher, new FixedSettings(new IdentitySettingsSnapshot()), _audit, _clock);

    private void LockNow(User user)
    {
        for (var i = 0; i < User.LockoutThreshold; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
    }

    private User ActiveUser(GlobalRole role = GlobalRole.User)
    {
        var user = User.Create(UserId.New(), UserName.Create("Diego"), "Diego", role, null, _clock.GetUtcNow());
        user.Activate(_clock.GetUtcNow());
        _users.User = user;
        _users.Credential = UserCredential.CreatePassword(UserCredentialId.New(), user.Id, _hasher.Hash(Password), _clock.GetUtcNow());
        return user;
    }

    private static PasswordLogin Login(string userName = "diego", string password = Password) => new(userName, password, Pwa, Address);

    private static GrantDenialReason Denied(GrantDecision d) => Assert.IsType<GrantDecision.Denied>(d).Reason;

    private AuditRecord Single(string action) => Assert.Single(_audit.Records, r => r.Action == action);

    [Fact]
    public async Task A_correct_password_grants_a_Pwa_subject_with_the_current_role_and_stamp_and_audits_the_success()
    {
        var user = ActiveUser(GlobalRole.Admin);
        user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var decision = await Sut().ExecuteAsync(Login("DIEGO"), CancellationToken.None);

        var subject = Assert.IsType<GrantDecision.Granted>(decision).Subject;
        Assert.Equal(user.Id, subject.UserId);
        Assert.Equal(GlobalRole.Admin, subject.Role);
        Assert.Equal(SessionKind.Pwa, subject.Kind);
        Assert.Null(subject.DeviceId);
        Assert.Equal(Pwa, subject.ClientId);
        Assert.Equal(user.SecurityStamp, subject.SecurityStamp);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.NotNull(_users.Credential!.LastUsedAt);

        var record = Single(IdentityAuditActions.LoginSucceeded);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.Anonymous, record.Principal);
        Assert.Equal(user.Id.Value, record.TargetId);
        Assert.Equal(Address, record.SourceAddress);
    }

    [Fact]
    public async Task The_subject_carries_the_stamp_the_user_had_when_the_password_was_verified()
    {
        var user = ActiveUser();
        var stamp = user.SecurityStamp;
        _lockout.BeforeNext = () => user.AcceptPasswordReset(); // the stamp changes while the success is being recorded

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.Equal(stamp, Assert.IsType<GrantDecision.Granted>(decision).Subject.SecurityStamp);
        Assert.NotEqual(stamp, user.SecurityStamp);
    }

    [Fact]
    public async Task A_wrong_password_is_denied_counts_the_failure_and_audits_bad_password()
    {
        var user = ActiveUser();

        var decision = await Sut().ExecuteAsync(Login(password: "otra contraseña distinta"), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal(1, user.FailedLoginCount);
        var record = Single(IdentityAuditActions.LoginFailed);
        Assert.Equal(AuditOutcome.Failed, record.Outcome);
        Assert.Equal("bad_password", record.Details["reason"]);
        Assert.Equal(user.Id.Value, record.TargetId);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.UserLocked);
    }

    [Fact]
    public async Task The_fifth_failure_locks_the_user_for_the_lockout_duration_and_audits_it()
    {
        var user = ActiveUser();
        for (var i = 0; i < 4; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var decision = await Sut().ExecuteAsync(Login(password: "incorrecta incorrecta"), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromMinutes(15), user.LockoutEndsAt);
        var locked = Single(IdentityAuditActions.UserLocked);
        Assert.Equal(AuditPrincipal.System, locked.Principal);
        Assert.Equal(user.Id.Value, locked.TargetId);
        Assert.Equal("account", locked.Details["scope"]);
        Assert.Equal("bad_password", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
    }

    [Fact]
    public async Task While_locked_even_the_correct_password_is_denied_and_nothing_is_counted()
    {
        var user = ActiveUser();
        for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(14));

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal("locked", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
        Assert.DoesNotContain(_audit.Records, r => r.Action is IdentityAuditActions.LoginSucceeded or IdentityAuditActions.UserLocked);
        Assert.Single(_hasher.Verified); // the work is done anyway: the answer does not reveal the lockout through time
    }

    [Fact]
    public async Task After_the_lockout_expires_the_correct_password_works_again()
    {
        var user = ActiveUser();
        for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(16));

        Assert.IsType<GrantDecision.Granted>(await Sut().ExecuteAsync(Login(), CancellationToken.None));
        Assert.Null(user.LockoutEndsAt);
    }

    [Fact]
    public async Task An_unknown_user_verifies_against_the_dummy_hash_and_audits_unknown_user()
    {
        var decision = await Sut().ExecuteAsync(Login("nadie"), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal([_hasher.DummyHash], _hasher.Verified);
        var record = Single(IdentityAuditActions.LoginFailed);
        Assert.Equal("unknown_user", record.Details["reason"]);
        Assert.Null(record.TargetId);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("con espacios")]
    [InlineData("")]
    [InlineData("ñandú")]
    public async Task A_name_that_cannot_exist_behaves_as_an_unknown_user_and_still_does_the_hashing_work(string userName)
    {
        var decision = await Sut().ExecuteAsync(Login(userName), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal([_hasher.DummyHash], _hasher.Verified);
        Assert.Equal("unknown_user", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
    }

    [Fact]
    public async Task A_user_pending_activation_has_no_credential_is_denied_and_is_not_counted()
    {
        var user = User.Create(UserId.New(), UserName.Create("diego"), "Diego", GlobalRole.User, null, _clock.GetUtcNow());
        _users.User = user;

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal([_hasher.DummyHash], _hasher.Verified);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal("pending", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
    }

    [Fact]
    public async Task A_deactivated_user_is_denied_even_with_the_correct_password_and_is_not_counted()
    {
        var user = ActiveUser();
        user.Deactivate(UserId.New(), _clock.GetUtcNow());

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal("deactivated", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.LoginSucceeded);
    }

    [Fact]
    public async Task Every_failure_reason_answers_with_the_same_denial()
    {
        var reasons = new List<GrantDenialReason>();
        reasons.Add(Denied(await Sut().ExecuteAsync(Login("nadie"), CancellationToken.None)));
        var user = ActiveUser();
        reasons.Add(Denied(await Sut().ExecuteAsync(Login(password: "incorrecta incorrecta"), CancellationToken.None)));
        user.Deactivate(UserId.New(), _clock.GetUtcNow());
        reasons.Add(Denied(await Sut().ExecuteAsync(Login(), CancellationToken.None)));

        Assert.All(reasons, r => Assert.Equal(GrantDenialReason.InvalidCredentials, r));
    }

    [Fact]
    public async Task A_correct_password_with_outdated_hash_parameters_is_rehashed_and_saved()
    {
        ActiveUser();
        _hasher.RehashNeeded = true;
        var before = _users.Credential!.Secret;

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.IsType<GrantDecision.Granted>(decision);
        Assert.NotEqual(before, _users.Credential!.Secret);
        Assert.StartsWith("$argon2id$", _users.Credential.Secret);
        Assert.NotNull(_users.Credential.LastUsedAt);
    }

    [Fact]
    public async Task The_audit_never_carries_the_password_or_the_hash()
    {
        ActiveUser();

        await Sut().ExecuteAsync(Login(password: "incorrecta incorrecta"), CancellationToken.None);
        await Sut().ExecuteAsync(Login(), CancellationToken.None);

        foreach (var record in _audit.Records)
        {
            Assert.DoesNotContain(record.Details.Values, v => v.Contains("incorrecta") || v.Contains(Password) || v.Contains("argon2id"));
            Assert.DoesNotContain(record.Details.Keys, k => k.Contains("password", StringComparison.OrdinalIgnoreCase));
        }
    }

    // Revisión final de E1, hallazgo 1: the counter is never a read-modify-write of the user, so a race cannot lose a failure.
    [Fact]
    public async Task A_failure_is_counted_by_the_atomic_lockout_store_and_the_user_is_not_rewritten()
    {
        var user = ActiveUser();
        _users.FailNextUpdateWithConcurrency = true; // a rewrite of the user would conflict: the failure must not depend on it

        var decision = await Sut().ExecuteAsync(Login(password: "incorrecta incorrecta"), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal(["failed"], _lockout.Calls);
        Assert.Equal(0, _users.Updates);
        Assert.Equal(1, user.FailedLoginCount);
        Assert.Equal("bad_password", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
    }

    [Fact]
    public async Task A_failure_that_finds_the_account_locked_by_a_concurrent_request_is_audited_as_locked_and_not_counted()
    {
        var user = ActiveUser();
        _lockout.BeforeNext = () => LockNow(user); // the fifth failure of another request got there first

        var decision = await Sut().ExecuteAsync(Login(password: "incorrecta incorrecta"), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal("locked", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.UserLocked); // audited once, by the other request
    }

    [Fact]
    public async Task A_correct_password_is_reset_by_the_conditional_store_and_the_user_is_not_rewritten()
    {
        var user = ActiveUser();
        user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _users.FailNextUpdateWithConcurrency = true;

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.IsType<GrantDecision.Granted>(decision);
        Assert.Equal(["succeeded"], _lockout.Calls);
        Assert.Equal(0, _users.Updates);
        Assert.Equal(0, user.FailedLoginCount);
    }

    [Fact]
    public async Task A_correct_password_that_loses_against_a_concurrent_lockout_is_denied_as_locked()
    {
        var user = ActiveUser();
        _lockout.BeforeNext = () => LockNow(user);

        var decision = await Sut().ExecuteAsync(Login(), CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidCredentials, Denied(decision));
        Assert.Equal("locked", Single(IdentityAuditActions.LoginFailed).Details["reason"]);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.LoginSucceeded);
        Assert.Null(_users.Credential!.LastUsedAt);
    }

    [Fact]
    public async Task The_login_subject_survives_a_rehash_but_not_a_new_password()
    {
        ActiveUser();
        var subject = Assert.IsType<GrantDecision.Granted>(await Sut().ExecuteAsync(Login(), CancellationToken.None)).Subject;
        _users.Credential!.ReplacePassword(_hasher.Hash("el mismo, con otros parámetros"));

        Assert.IsType<GrantDecision.Granted>(await Grants().ValidateSessionAsync(subject, CancellationToken.None));

        _clock.Advance(TimeSpan.FromSeconds(1));
        _users.Credential!.ChangePassword(_hasher.Hash("otra contraseña distinta"), _clock.GetUtcNow());

        Assert.Equal(GrantDenialReason.SecurityStampChanged, Denied(await Grants().ValidateSessionAsync(subject, CancellationToken.None)));
    }

    // ---- IIdentityGrantService.ValidateSessionAsync (Pwa and OAuthClient Sessions) ----

    private readonly FakeClientGrants _grants = new();

    private IdentityGrantService Grants() => new(Sut(), new ValidateSession(_users, null!, _grants, _clock), null!, null!, null!, null!, _audit, _clock, _grants);

    private static SessionSubject Subject(User user, SessionKind kind = SessionKind.Pwa, string? stamp = null) =>
        new(user.Id, GlobalRole.User, kind, null, Pwa, stamp ?? user.SecurityStamp);

    [Theory]
    [InlineData(SessionKind.Pwa)]
    [InlineData(SessionKind.OAuthClient)]
    public async Task A_session_of_an_active_user_with_the_same_stamp_is_valid_and_carries_the_current_role(SessionKind kind)
    {
        var user = ActiveUser(GlobalRole.Superadmin);

        var subject = Subject(user, kind);
        if (kind == SessionKind.OAuthClient)
            subject = subject with { GrantId = _grants.Seed(user.Id, subject.ClientId, _clock.GetUtcNow()).Id.Value };

        var decision = await Grants().ValidateSessionAsync(subject, CancellationToken.None);

        Assert.Equal(GlobalRole.Superadmin, Assert.IsType<GrantDecision.Granted>(decision).Subject.Role);
    }

    [Fact]
    public async Task A_regenerated_stamp_invalidates_a_Pwa_session()
    {
        var user = ActiveUser();
        var old = user.SecurityStamp;
        user.RegenerateSecurityStamp();

        var decision = await Grants().ValidateSessionAsync(Subject(user, stamp: old), CancellationToken.None);

        Assert.Equal(GrantDenialReason.SecurityStampChanged, Denied(decision));
    }

    [Fact]
    public async Task A_deactivated_or_missing_user_invalidates_the_session()
    {
        var user = ActiveUser();
        var subject = Subject(user);
        user.Deactivate(UserId.New(), _clock.GetUtcNow());
        Assert.Equal(GrantDenialReason.UserNotActive, Denied(await Grants().ValidateSessionAsync(subject, CancellationToken.None)));

        _users.User = null;
        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await Grants().ValidateSessionAsync(subject, CancellationToken.None)));
    }

    [Fact]
    public async Task A_locked_user_keeps_a_valid_session()
    {
        // The lockout stops new logins; it does not close Sessions (identity.md 6.5 lists what invalidates one).
        var user = ActiveUser();
        for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        Assert.IsType<GrantDecision.Granted>(await Grants().ValidateSessionAsync(Subject(user), CancellationToken.None));
    }
}
