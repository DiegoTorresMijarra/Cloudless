using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Reauthentication;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using ContractRole = DeviceCloud.Identity.Contracts.GlobalRole;
using SessionKind = DeviceCloud.Identity.Contracts.SessionKind;
using Users = DeviceCloud.Unit.Tests.Identity.AuthenticatePasswordTests;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0303: <c>Reauthenticate</c> and <c>IReauthenticationVerifier</c> with fakes (ADR-0017, application layer).</summary>
public sealed class ReauthenticationTests
{
    private const string Password = "caballo grapa batería";
    private const string Wrong = "otra contraseña distinta";
    private const string Address = "192.0.2.10";
    private static readonly Guid Target = Guid.NewGuid();

    private sealed class FakeSecrets : ISecretGenerator
    {
        public string NewClientSecret() => throw new NotSupportedException();

        private int _counter;
        public GeneratedToken NewToken(TokenKind kind) => throw new NotSupportedException();
        public SecretHash HashToken(string token) => SecretHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        public string NewReauthenticationProof() => "dc_rp_secret" + ++_counter;
    }

    /// <summary>Keeps the proofs in memory and consumes them with the domain rules.</summary>
    private sealed class FakeProofs : IReauthenticationProofRepository
    {
        public List<ReauthenticationProof> Items { get; } = [];

        public Task AddAsync(ReauthenticationProof proof, CancellationToken ct)
        {
            Items.Add(proof);
            return Task.CompletedTask;
        }

        public Task<bool> TryConsumeAsync(SecretHash hash, UserId userId, SessionId sessionId, string purpose, Guid targetId, DateTimeOffset now,
            CancellationToken ct) =>
            Task.FromResult(Items.SingleOrDefault(p => p.ProofHash.Equals(hash)) is { } proof
                && proof.Consume(userId, sessionId, purpose, targetId, now) is null);

        public Task<ReauthenticationProof?> FindAsync(SecretHash hash, CancellationToken ct) =>
            Task.FromResult(Items.SingleOrDefault(p => p.ProofHash.Equals(hash)));

        public Task<int> DeleteSpentAsync(DateTimeOffset before, int limit, CancellationToken ct) => throw new NotSupportedException();
    }

    private readonly Users.FakeUsers _users = new();
    private readonly FakeLockoutStore _lockout;
    private readonly Users.FakeHasher _hasher = new();
    private readonly FakeSecrets _secrets = new();
    private readonly FakeProofs _proofs = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _session = Guid.NewGuid();

    public ReauthenticationTests() => _lockout = new FakeLockoutStore(id => _users.User is { } u && u.Id == id ? u : null);

    private Reauthenticate Sut() => new(_users, _lockout, _hasher, _secrets, _proofs, new CheckInteractiveSession(_audit, _clock),
        new Users.FixedSettings(new IdentitySettingsSnapshot()), _audit, _clock);

    private ReauthenticationVerifier Verifier() => new(_proofs, _secrets, _audit, _clock);

    private User ActiveUser()
    {
        var user = User.Create(UserId.New(), UserName.Create("Diego"), "Diego", GlobalRole.Admin, null, _clock.GetUtcNow());
        user.Activate(_clock.GetUtcNow());
        _users.User = user;
        _users.Credential = UserCredential.CreatePassword(UserCredentialId.New(), user.Id, _hasher.Hash(Password), _clock.GetUtcNow());
        return user;
    }

    private CurrentPrincipal Pwa(User user, Guid? session = null) =>
        new(PrincipalType.User, user.Id.Value, user.Id.Value, ContractRole.Admin, null, session ?? _session, SessionKind.Pwa);

    private Task<ReauthenticationResult> Run(User user, string password = Password, string address = Address) =>
        Sut().ExecuteAsync(Pwa(user), password, "approval", Target, address, CancellationToken.None);

    private Task<ReauthenticationCheck> Consume(User user, string proof, Guid? target = null, Guid? session = null, string purpose = "approval") =>
        Verifier().ConsumeAsync(Pwa(user, session), purpose, target ?? Target, proof, CancellationToken.None);

    private AuditRecord Single(string action) => Assert.Single(_audit.Records, r => r.Action == action);

    [Fact]
    public async Task The_right_password_gives_a_proof_of_five_minutes_stores_only_its_hash_and_audits_it()
    {
        var user = ActiveUser();
        user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var result = await Run(user);

        Assert.Null(result.ErrorCode);
        Assert.StartsWith("dc_rp_", result.Proof);
        Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromMinutes(5), result.ExpiresAt);
        var stored = Assert.Single(_proofs.Items);
        Assert.Equal(_secrets.HashToken(result.Proof!), stored.ProofHash);
        Assert.Equal((user.Id, new SessionId(_session), "approval", Target), (stored.UserId, stored.SessionId, stored.Purpose, stored.TargetId));
        Assert.Equal(0, user.FailedLoginCount);
        var record = Single(IdentityAuditActions.ReauthenticationSucceeded);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(user.Id.Value), record.Principal);
        Assert.Equal("approval", record.Details["purpose"]);
        Assert.Equal(Target.ToString(), record.Details["targetId"]);
        Assert.Equal(Address, record.SourceAddress);
    }

    [Fact]
    public async Task Old_password_parameters_are_rehashed()
    {
        var user = ActiveUser();
        var old = _users.Credential!.Secret;
        _hasher.RehashNeeded = true;

        await Run(user);

        Assert.NotEqual(old, _users.Credential!.Secret);
    }

    [Fact]
    public async Task A_wrong_password_answers_invalid_current_password_counts_and_audits_bad_password()
    {
        var user = ActiveUser();

        var result = await Run(user, Wrong);

        Assert.Equal("invalid_current_password", result.ErrorCode);
        Assert.Equal(1, user.FailedLoginCount);
        Assert.Empty(_proofs.Items);
        var record = Single(IdentityAuditActions.ReauthenticationFailed);
        Assert.Equal(AuditOutcome.Failed, record.Outcome);
        Assert.Equal("bad_password", record.Details["reason"]);
        Assert.Equal(Target.ToString(), record.Details["targetId"]);
    }

    // Escenario: el bloqueo es el mismo que el del login (ámbito por cuenta: también desde direcciones distintas)
    [Fact]
    public async Task Five_failures_from_two_addresses_lock_the_account_for_any_address()
    {
        var user = ActiveUser();
        for (var i = 0; i < 3; i++) await Run(user, Wrong, "192.0.2.1");
        for (var i = 0; i < 2; i++) await Run(user, Wrong, "192.0.2.2");

        var result = await Run(user, Password, "192.0.2.3");

        Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal("account_locked", result.ErrorCode);
    }

    [Fact]
    public async Task The_fifth_failure_answers_invalid_current_password_and_locks_and_audits_the_lock()
    {
        var user = ActiveUser();
        for (var i = 0; i < 4; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));

        var result = await Run(user, Wrong);

        Assert.Equal("invalid_current_password", result.ErrorCode);
        Assert.True(user.IsLockedOut(_clock.GetUtcNow()));
        Assert.Equal("bad_password", Single(IdentityAuditActions.ReauthenticationFailed).Details["reason"]);
        var locked = Single(IdentityAuditActions.UserLocked);
        Assert.Equal(AuditPrincipal.System, locked.Principal);
        Assert.Equal(user.Id.Value, locked.TargetId);
    }

    // A concurrent deactivation is not a lockout: neither the answer nor the audit may claim one.
    [Theory]
    [InlineData(Password)]
    [InlineData(Wrong)]
    public async Task A_user_no_longer_active_when_reread_answers_invalid_current_password_and_audits_no_lockout(string password)
    {
        var user = ActiveUser();
        _lockout.BeforeNext = () =>
        {
            for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
            user.Deactivate(UserId.New(), _clock.GetUtcNow());
        };

        var result = await Run(user, password);

        Assert.Equal("invalid_current_password", result.ErrorCode);
        Assert.Null(result.RetryAfterSeconds);
        Assert.Empty(_proofs.Items);
        Assert.DoesNotContain(_audit.Records, r => r.Details.TryGetValue("reason", out var reason) && reason == "locked");
    }

    [Fact]
    public async Task While_locked_it_answers_account_locked_with_the_remaining_time_without_verifying_the_password()
    {
        var user = ActiveUser();
        for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        _clock.Advance(TimeSpan.FromMinutes(14));

        var result = await Run(user);

        Assert.Equal("account_locked", result.ErrorCode);
        Assert.Equal(60, result.RetryAfterSeconds);
        Assert.Empty(_hasher.Verified);
        Assert.Empty(_proofs.Items);
        Assert.Equal("locked", Single(IdentityAuditActions.ReauthenticationFailed).Details["reason"]);
    }

    [Fact]
    public async Task A_lockout_that_wins_over_the_right_password_gives_no_proof()
    {
        var user = ActiveUser();
        _lockout.BeforeNext = () =>
        {
            for (var i = 0; i < 5; i++) user.RegisterFailedLogin(_clock.GetUtcNow(), TimeSpan.FromMinutes(15));
        };

        var result = await Run(user);

        Assert.Equal("account_locked", result.ErrorCode);
        Assert.Equal(900, result.RetryAfterSeconds);
        Assert.Empty(_proofs.Items);
    }

    [Theory]
    [InlineData(PrincipalType.Token, null, "interactive_session_required")]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient, "interactive_session_required")]
    [InlineData(PrincipalType.Device, SessionKind.Device, "session_kind_not_allowed")]
    public async Task Only_a_Pwa_Session_can_reauthenticate(PrincipalType type, SessionKind? kind, string code)
    {
        var user = ActiveUser();
        var principal = new CurrentPrincipal(type, Guid.NewGuid(), user.Id.Value, ContractRole.Admin, null, _session, kind);

        var result = await Sut().ExecuteAsync(principal, Password, "approval", Target, Address, CancellationToken.None);

        Assert.Equal(code, result.ErrorCode);
        Assert.Empty(_hasher.Verified);
        Assert.Empty(_proofs.Items);
        Assert.Equal(AuditOutcome.Denied, Single(IdentityAuditActions.AccessDenied).Outcome);
    }

    [Theory]
    [InlineData("other", "6b1f0d0e-0000-7000-8000-000000000001", "invalid_purpose")]
    [InlineData(null, "6b1f0d0e-0000-7000-8000-000000000001", "invalid_purpose")]
    [InlineData("approval", null, "invalid_request")]
    [InlineData("approval", "00000000-0000-0000-0000-000000000000", "invalid_request")]
    public async Task An_unknown_purpose_or_no_object_is_rejected(string? purpose, string? target, string code)
    {
        var user = ActiveUser();

        var result = await Sut().ExecuteAsync(Pwa(user), Password, purpose, target is null ? null : Guid.Parse(target), Address,
            CancellationToken.None);

        Assert.Equal(code, result.ErrorCode);
        Assert.Empty(_proofs.Items);
    }

    [Fact]
    public async Task A_valid_proof_is_consumed()
    {
        var user = ActiveUser();
        var proof = (await Run(user)).Proof!;

        var check = await Consume(user, proof);

        Assert.Equal(ReauthenticationCheck.Valid, check);
        Assert.NotNull(Assert.Single(_proofs.Items).ConsumedAt);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.ReauthenticationProofRejected);
    }

    [Theory]
    [InlineData("unknown", ReauthenticationFailure.Unknown)]
    [InlineData("expired", ReauthenticationFailure.Expired)]
    [InlineData("consumed", ReauthenticationFailure.Consumed)]
    [InlineData("other_session", ReauthenticationFailure.OtherSession)]
    [InlineData("other_target", ReauthenticationFailure.OtherTarget)]
    public async Task A_rejected_proof_says_why_is_audited_and_is_not_consumed(string reason, ReauthenticationFailure expected)
    {
        var user = ActiveUser();
        var proof = (await Run(user)).Proof!;
        Guid? session = null;
        var target = Target;
        if (reason == "unknown") proof = "dc_rp_invented";
        if (reason == "expired") _clock.Advance(TimeSpan.FromMinutes(5));
        if (reason == "consumed") await Consume(user, proof);
        if (reason == "other_session") session = Guid.NewGuid();
        if (reason == "other_target") target = Guid.NewGuid();
        var consumedBefore = _proofs.Items[0].ConsumedAt;

        var check = await Consume(user, proof, target, session);

        Assert.Equal(ReauthenticationCheck.Invalid(expected), check);
        Assert.Equal(consumedBefore, _proofs.Items[0].ConsumedAt);
        var record = Single(IdentityAuditActions.ReauthenticationProofRejected);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(AuditPrincipal.User(user.Id.Value), record.Principal);
        Assert.Equal(reason, record.Details["reason"]);
        Assert.Equal(target.ToString(), record.Details["targetId"]);
        Assert.DoesNotContain(record.Details.Values, v => v.Contains("dc_rp_"));
    }
}
