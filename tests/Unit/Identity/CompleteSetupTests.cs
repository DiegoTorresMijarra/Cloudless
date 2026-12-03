using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Passwords;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Setup;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0021: GetSetupStatus and CompleteSetup with fakes (ADR-0017, application layer).</summary>
public sealed class CompleteSetupTests
{
    private const string Code = "ABCD-EFGH-JKMN";
    private const string Password = "caballo grapa batería";

    private sealed class FakeInstallations : IInstallationRepository
    {
        public bool Completed { get; set; }
        public bool LoseRace { get; set; }
        public int Attempts { get; private set; }
        public User? Superadmin { get; private set; }
        public UserCredential? Credential { get; private set; }

        public Task<bool> IsCompletedAsync(CancellationToken ct) => Task.FromResult(Completed);

        public Task<bool> TryCompleteAsync(User superadmin, UserCredential password, CancellationToken ct)
        {
            Attempts++;
            if (Completed || LoseRace) return Task.FromResult(false);
            Completed = true;
            Superadmin = superadmin;
            Credential = password;
            return Task.FromResult(true);
        }
    }

    private sealed class FakeEvents : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class FakeCodeStore : IInstallationCodeStore
    {
        public bool Invalidated { get; private set; }
        public bool Verify(string? code) => !Invalidated && code == Code;
        public void Invalidate() => Invalidated = true;
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string password) =>
            "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHQ$" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password)).TrimEnd('=');

        public PasswordVerification Verify(string password, string phc) => PasswordVerification.Failed;
        public string DummyHash => Hash("dummy");
    }

    private sealed class CommonList : ICommonPasswordList
    {
        public bool Contains(string normalizedPassword) => normalizedPassword.Equals("password", StringComparison.OrdinalIgnoreCase);
    }

    private readonly FakeInstallations _installations = new();
    private readonly FakeCodeStore _codes = new();
    private readonly FakeAuditLog _audit = new();
    private readonly FakeEvents _events = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 12, 0, 0, TimeSpan.Zero));

    private CompleteSetup Sut() =>
        new(_installations, _codes, new PasswordPolicyValidator(new CommonList()), new FakeHasher(), _audit, _clock, _events);

    private static CompleteSetupCommand Command(string? code = Code, string? userName = "admin", string? password = Password) =>
        new(code, userName, "Administrador", password, "192.0.2.10");

    [Fact]
    public async Task Creates_an_active_superadmin_with_its_credential_and_invalidates_the_code()
    {
        var result = await Sut().ExecuteAsync(Command(), CancellationToken.None);

        Assert.True(result.Succeeded);
        var user = Assert.IsType<User>(_installations.Superadmin);
        Assert.Equal(user.Id.Value, result.UserId);
        Assert.Equal(GlobalRole.Superadmin, user.Role);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal("admin", user.UserName.Value);
        Assert.StartsWith("$argon2id$", _installations.Credential!.Secret);
        Assert.True(_codes.Invalidated);
    }

    // Escenario: el asistente de primer arranque también publica UserCreated (CreatedBy nulo)
    [Fact]
    public async Task Completing_the_wizard_publishes_UserCreated_of_the_superadmin_without_a_creator()
    {
        var result = await Sut().ExecuteAsync(Command(), CancellationToken.None);

        var created = Assert.IsType<UserCreated>(Assert.Single(_events.Published));
        Assert.Equal(new UserCreated(result.UserId!.Value, DeviceCloud.Identity.Contracts.GlobalRole.Superadmin, null), created);
    }

    [Fact]
    public async Task Losing_the_race_publishes_nothing()
    {
        _installations.LoseRace = true;

        await Sut().ExecuteAsync(Command(), CancellationToken.None);

        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task Audits_setup_completed_and_user_created_without_secrets()
    {
        var result = await Sut().ExecuteAsync(Command(), CancellationToken.None);

        Assert.Equal([IdentityAuditActions.SetupCompleted, IdentityAuditActions.UserCreated], _audit.Records.Select(r => r.Action));
        Assert.All(_audit.Records, r =>
        {
            Assert.Equal(AuditOutcome.Succeeded, r.Outcome);
            Assert.Equal(result.UserId, r.TargetId);
            Assert.Equal("192.0.2.10", r.SourceAddress);
            Assert.DoesNotContain(r.Details, d => d.Value.Contains(Code) || d.Value.Contains("caballo"));
        });
    }

    [Fact]
    public async Task A_completed_installation_answers_setup_already_completed_without_auditing_a_denial()
    {
        _installations.Completed = true;

        var result = await Sut().ExecuteAsync(Command(code: "WRONG"), CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.SetupAlreadyCompleted, result.ErrorCode);
        Assert.Equal(0, _installations.Attempts);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_wrong_code_is_denied_and_audited_before_the_policy_and_does_not_consume_the_code()
    {
        var result = await Sut().ExecuteAsync(Command(code: "ZZZZ-ZZZZ-ZZZZ", password: "password"), CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InstallationCodeInvalid, result.ErrorCode);
        Assert.Empty(result.Reasons); // the policy was not evaluated
        Assert.False(_codes.Invalidated);
        Assert.Equal(0, _installations.Attempts);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(AuditPrincipalType.Anonymous, record.Principal.Type);
        Assert.Equal("192.0.2.10", record.SourceAddress);
        Assert.DoesNotContain(record.Details, d => d.Value.Contains("ZZZZ"));
    }

    [Fact]
    public async Task A_policy_violation_lists_the_reasons_and_creates_nothing()
    {
        var result = await Sut().ExecuteAsync(Command(password: "password"), CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.PasswordPolicyViolation, result.ErrorCode);
        Assert.Contains(PasswordPolicyReasons.TooShort, result.Reasons);
        Assert.Contains(PasswordPolicyReasons.CommonPassword, result.Reasons);
        Assert.Equal(0, _installations.Attempts);
        Assert.False(_codes.Invalidated);
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("bad name!")]
    [InlineData(null)]
    public async Task An_invalid_user_name_is_reported(string? userName)
    {
        var result = await Sut().ExecuteAsync(Command(userName: userName), CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.InvalidUserName, result.ErrorCode);
        Assert.Equal(0, _installations.Attempts);
    }

    [Fact]
    public async Task Losing_the_race_answers_setup_already_completed_and_audits_nothing()
    {
        _installations.LoseRace = true;

        var result = await Sut().ExecuteAsync(Command(), CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.SetupAlreadyCompleted, result.ErrorCode);
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Status_is_the_negation_of_the_installation(bool completed, bool required)
    {
        _installations.Completed = completed;

        var status = await new GetSetupStatus(_installations).ExecuteAsync(CancellationToken.None);

        Assert.Equal(required, status.SetupRequired);
    }
}
