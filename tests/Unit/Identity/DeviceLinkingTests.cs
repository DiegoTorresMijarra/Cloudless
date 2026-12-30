using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Devices;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using SessionKind = DeviceCloud.Identity.Contracts.SessionKind;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>
/// Issue 0028, application layer (ADR-0017): <c>IssueDeviceLinkCode</c>, <c>RedeemDeviceLinkCode</c> and <c>CompleteDeviceLink</c> with fakes.
/// </summary>
public sealed class DeviceLinkingTests
{
    private sealed class FakeUsers : IUserRepository
    {
        public Dictionary<Guid, User> Users { get; } = [];
        public Task<User?> GetAsync(UserId id, CancellationToken ct) => Task.FromResult(Users.GetValueOrDefault(id.Value));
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

    private sealed class FakeCodes : IDeviceLinkCodeRepository
    {
        public List<DeviceLinkCode> Codes { get; } = [];

        public Task AddAsync(DeviceLinkCode code, CancellationToken ct)
        {
            foreach (var other in Codes.Where(c => c.UserId == code.UserId))
                other.Invalidate(code.CreatedAt);
            Codes.Add(code);
            return Task.CompletedTask;
        }

        public Task<DeviceLinkCode?> FindActiveAsync(SecretHash hash, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult(Codes.FirstOrDefault(c => c.CodeHash == hash && c.IsValid(at)));

        public Task<DeviceLinkCode?> TryRedeemAsync(SecretHash hash, DateTimeOffset at, DeviceId deviceId, CancellationToken ct)
        {
            var code = Codes.FirstOrDefault(c => c.CodeHash == hash && c.IsValid(at) && (c.TargetDeviceId is null || c.TargetDeviceId == deviceId));
            code?.Redeem(at, deviceId);
            return Task.FromResult(code);
        }

        public Task InvalidateActiveForDeviceAsync(DeviceId deviceId, DateTimeOffset at, CancellationToken ct)
        {
            foreach (var code in Codes.Where(c => c.TargetDeviceId == deviceId)) code.Invalidate(at);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDevices : IDeviceRepository
    {
        public List<Device> Devices { get; } = [];
        public Task<Device?> GetAsync(DeviceId id, CancellationToken ct) => Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Device>>(Devices.Where(d => d.UserId == userId && (includeRevoked || d.RevokedAt is null)).ToList());
        public Task AddAsync(Device device, CancellationToken ct) { Devices.Add(device); return Task.CompletedTask; }
        public Task UpdateAsync(Device device, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> TrySetCredentialAsync(DeviceId id, SessionId session, CancellationToken ct)
        {
            var device = Devices.FirstOrDefault(d => d.Id == id);
            if (device is null || device.RevokedAt is not null || device.CredentialId is not null) return Task.FromResult(false);
            device.CompleteLink(session);
            return Task.FromResult(true);
        }

        public Task<bool> TryRelinkAsync(DeviceId id, SessionId session, DateTimeOffset at, CancellationToken ct)
        {
            var device = Devices.FirstOrDefault(d => d.Id == id);
            if (device is null || device.Status != DeviceStatus.RelinkRequired) return Task.FromResult(false);
            device.Relink(session, at);
            return Task.FromResult(true);
        }

        public Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) =>
            Task.FromResult(Devices.FirstOrDefault(d => d.Id == id)?.OnRefreshReuseDetected(session) ?? false);

        public Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult(Devices.FirstOrDefault(d => d.Id == id)?.TouchLastSeen(at) ?? false);
    }

    private sealed class FakeEvents : IIdentityEventPublisher
    {
        public List<IIdentityEvent> Published { get; } = [];
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new();
    }

    private static readonly ClientId Agent = new("devicecloud-agent");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeCodes _codes = new();
    private readonly FakeDevices _devices = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAuditLog _audit = new();
    private readonly User _diego;

    public DeviceLinkingTests()
    {
        _diego = Add("diego");
    }

    private User Add(string name, bool active = true)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, GlobalRole.User, null, _clock.GetUtcNow());
        if (active) user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private IssueDeviceLinkCode Issuer() => new(_users, _codes, _devices, new FakeSettings(), _audit, _clock);
    private RedeemDeviceLinkCode Redeemer() => new(_users, _codes, _devices, _clock);
    private CompleteDeviceLink Completer() => new(_devices, _events, _audit, _clock);

    private async Task<string> IssueAsync(User? user = null)
    {
        var result = await Issuer().ExecuteAsync((user ?? _diego).Id.Value, "192.0.2.7", CancellationToken.None);
        Assert.True(result.Succeeded, result.ErrorCode);
        return result.Code!;
    }

    private ValidateSession Validator() => new(_users, _devices, new FakeClientGrants(), _clock);

    private Task<GrantDecision> RedeemAsync(string? code, string? name = "Portátil", string? platform = "linux") =>
        Redeemer().ExecuteAsync(new DeviceLinkRedemption(code, name, platform, Agent, "198.51.100.4"), CancellationToken.None);

    private static GrantDenialReason Denied(GrantDecision decision) => Assert.IsType<GrantDecision.Denied>(decision).Reason;

    // Escenario: vinculación correcta
    [Fact]
    public async Task Diego_generates_a_code_of_8_symbols_that_is_stored_only_as_a_hash_and_the_audit_does_not_carry_it()
    {
        var code = await IssueAsync();

        Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}$", code);
        var stored = Assert.Single(_codes.Codes);
        Assert.Equal(_diego.Id, stored.UserId);
        Assert.Equal(LinkCodeFormat.Hash(LinkCodeFormat.Normalize(code)!), stored.CodeHash);
        Assert.Equal(_clock.GetUtcNow() + new IdentitySettingsSnapshot().DeviceLinkCodeLifetime, stored.ExpiresAt);
        Assert.Null(stored.TargetDeviceId);

        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceLinkCodeIssued, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(_diego.Id.Value, record.Principal.Id);
        Assert.DoesNotContain(record.Details.Values, v => v.Contains(code.Replace("-", ""), StringComparison.OrdinalIgnoreCase) || v.Contains(code, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(record.Details.Keys, k => k.Contains("code", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_result_carries_the_expiry_of_the_code()
    {
        var result = await Issuer().ExecuteAsync(_diego.Id.Value, null, CancellationToken.None);

        Assert.Equal(_clock.GetUtcNow().AddMinutes(10), result.ExpiresAt);
    }

    // Escenario: código caducado o sustituido
    [Fact]
    public async Task A_new_code_replaces_the_previous_one_of_the_same_user()
    {
        var first = await IssueAsync();
        var second = await IssueAsync();

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(first)));
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(second));
    }

    [Fact]
    public async Task A_user_who_is_not_active_cannot_generate_a_code()
    {
        var pending = Add("pendiente", active: false);

        var result = await Issuer().ExecuteAsync(pending.Id.Value, "192.0.2.7", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotActive, result.ErrorCode);
        Assert.Empty(_codes.Codes);
    }

    // Escenario: vinculación correcta
    [Fact]
    public async Task Redeeming_creates_the_Device_of_the_user_who_generated_the_code_and_returns_its_subject()
    {
        var code = await IssueAsync();

        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(code.ToLowerInvariant(), "  Portátil ", "linux"));

        var device = Assert.Single(_devices.Devices);
        Assert.Equal(_diego.Id, device.UserId);
        Assert.Equal("Portátil", device.Name);
        Assert.Equal(DevicePlatform.Linux, device.Platform);
        Assert.Equal(device.Id, granted.Subject.DeviceId);
        Assert.Equal(SessionKind.Device, granted.Subject.Kind);
        Assert.Equal(_diego.Id, granted.Subject.UserId);
        Assert.Equal(Agent, granted.Subject.ClientId);
        Assert.Equal(_diego.SecurityStamp, granted.Subject.SecurityStamp);
        Assert.Equal(device.Id, _codes.Codes.Single().RedeemedDeviceId);
    }

    [Fact]
    public async Task Once_the_adapter_has_issued_the_Session_the_Device_is_active_the_link_is_audited_and_DeviceLinked_is_published()
    {
        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync()));
        var deviceId = granted.Subject.DeviceId!.Value;
        var session = SessionId.New();
        _audit.Records.Clear();

        var ok = await Completer().ExecuteAsync(deviceId, session, "198.51.100.4", CancellationToken.None);

        Assert.True(ok);
        var device = Assert.Single(_devices.Devices);
        Assert.Equal(session, device.CredentialId);
        Assert.Equal(DeviceStatus.Active, device.Status);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceLinked, record.Action);
        Assert.Equal(deviceId.Value, record.TargetId);
        Assert.Equal("Portátil", record.Details["name"]);
        Assert.Equal("linux", record.Details["platform"]);
        Assert.Equal(_diego.Id.Value, record.Principal.OnBehalfOfUserId);
        var linked = Assert.IsType<DeviceLinked>(Assert.Single(_events.Published));
        Assert.Equal(new DeviceLinked(deviceId.Value, _diego.Id.Value, "linux"), linked);
    }

    [Fact]
    public async Task If_another_exchange_won_the_credential_the_link_is_not_completed_and_nothing_is_published()
    {
        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync()));
        var deviceId = granted.Subject.DeviceId!.Value;
        Assert.True(await Completer().ExecuteAsync(deviceId, SessionId.New(), null, CancellationToken.None));
        _audit.Records.Clear();
        _events.Published.Clear();

        Assert.False(await Completer().ExecuteAsync(deviceId, SessionId.New(), null, CancellationToken.None));

        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_revoked_Device_does_not_get_a_credential()
    {
        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync()));
        var deviceId = granted.Subject.DeviceId!.Value;
        _devices.Devices.Single().Revoke(_diego.Id, _clock.GetUtcNow());

        Assert.False(await Completer().ExecuteAsync(deviceId, SessionId.New(), null, CancellationToken.None));
    }

    // Escenario: código usado dos veces
    [Fact]
    public async Task A_code_that_was_already_redeemed_is_invalid_grant_and_creates_no_Device()
    {
        var code = await IssueAsync();
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(code));

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(code, "Otro")));

        Assert.Single(_devices.Devices);
    }

    // Escenario: código caducado o sustituido
    [Theory]
    [InlineData(11)]
    [InlineData(600)]
    public async Task A_code_older_than_the_lifetime_is_invalid_grant(int minutes)
    {
        var code = await IssueAsync();
        _clock.Advance(TimeSpan.FromMinutes(minutes));

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(code)));
        Assert.Empty(_devices.Devices);
    }

    [Theory]
    [InlineData("ZZZZ-ZZZZ")]   // a made-up code
    [InlineData("nonsense")]    // cannot be a code
    [InlineData("")]
    [InlineData(null)]
    public async Task An_unknown_or_malformed_code_is_invalid_grant_like_an_expired_one(string? code)
    {
        await IssueAsync();

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(code)));
        Assert.Empty(_devices.Devices);
    }

    [Fact]
    public async Task The_user_must_still_be_active_when_the_code_is_redeemed()
    {
        var code = await IssueAsync();
        _diego.Deactivate(_diego.Id, _clock.GetUtcNow());

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(code)));
        Assert.Empty(_devices.Devices);
    }

    // Escenario: plataforma o nombre inválidos
    [Theory]
    [InlineData("Portátil", "ios")]
    [InlineData("Portátil", "")]
    [InlineData("Portátil", null)]
    [InlineData("", "linux")]
    [InlineData("   ", "linux")]
    [InlineData(null, "linux")]
    public async Task An_invalid_name_or_platform_is_invalid_request_and_the_code_is_not_consumed(string? name, string? platform)
    {
        var code = await IssueAsync();

        Assert.Equal(GrantDenialReason.InvalidRequest, Denied(await RedeemAsync(code, name, platform)));

        Assert.Empty(_devices.Devices);
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(code));
    }

    [Fact]
    public async Task A_name_longer_than_64_characters_is_invalid_request_even_for_an_unknown_code()
    {
        Assert.Equal(GrantDenialReason.InvalidRequest, Denied(await RedeemAsync("ZZZZ-ZZZZ", new string('n', 65), "linux")));
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync(), new string('n', 64), "windows"));
    }

    [Theory]
    [InlineData("android", DevicePlatform.Android)]
    [InlineData("windows", DevicePlatform.Windows)]
    [InlineData("linux", DevicePlatform.Linux)]
    public async Task The_three_platforms_are_accepted(string platform, DevicePlatform expected)
    {
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync(), "Equipo", platform));

        Assert.Equal(expected, Assert.Single(_devices.Devices).Platform);
    }

    [Fact]
    public async Task A_relink_code_of_an_active_Device_does_not_create_another_one()
    {
        // A code that targets a Device never creates a new one; an Active target cannot be relinked.
        var target = Device.Link(DeviceId.New(), _diego.Id, "Viejo", DevicePlatform.Linux, SessionId.New(), _clock.GetUtcNow());
        var code = LinkCodeFormat.Generate();
        _codes.Codes.Add(DeviceLinkCode.Issue(DeviceLinkCodeId.New(), _diego.Id, LinkCodeFormat.Hash(code), _clock.GetUtcNow(), TimeSpan.FromMinutes(10), target.Id));

        Assert.Equal(GrantDenialReason.InvalidGrant, Denied(await RedeemAsync(LinkCodeFormat.Display(code))));
        Assert.Empty(_devices.Devices);
    }

    // Validación por petición de una Sesión Device: usuario activo, Dispositivo suyo y no revocado y, desde 0034, la Sesión es la vigente
    // (SessionId == Device.CredentialId, Q64).
    private async Task<SessionSubject> LinkedSubjectAsync()
    {
        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await IssueAsync()));
        var session = SessionId.New();
        Assert.True(await Completer().ExecuteAsync(granted.Subject.DeviceId!.Value, session, null, CancellationToken.None));
        return granted.Subject with { Session = session };
    }

    [Fact]
    public async Task A_Device_Session_is_valid_while_the_user_is_active_and_the_Device_is_not_revoked()
    {
        var subject = await LinkedSubjectAsync();

        var again = Assert.IsType<GrantDecision.Granted>(await Validator().ExecuteAsync(subject, CancellationToken.None));

        Assert.Equal(SessionKind.Device, again.Subject.Kind);
        Assert.Equal(subject.DeviceId, again.Subject.DeviceId);
        Assert.Equal(subject.Session, again.Subject.Session);
    }

    [Fact]
    public async Task A_Device_Session_of_a_revoked_Device_is_denied()
    {
        var subject = await LinkedSubjectAsync();
        _devices.Devices.Single().Revoke(_diego.Id, _clock.GetUtcNow());

        Assert.Equal(GrantDenialReason.DeviceNotActive, Denied(await Validator().ExecuteAsync(subject, CancellationToken.None)));
    }

    [Fact]
    public async Task A_Device_Session_does_not_depend_on_the_SecurityStamp_but_a_user_who_is_no_longer_active_denies_it()
    {
        var subject = await LinkedSubjectAsync();
        Assert.IsType<GrantDecision.Granted>(await Validator().ExecuteAsync(subject with { SecurityStamp = "other" }, CancellationToken.None));

        _diego.Deactivate(_diego.Id, _clock.GetUtcNow());
        Assert.Equal(GrantDenialReason.UserNotActive, Denied(await Validator().ExecuteAsync(subject, CancellationToken.None)));
    }

    [Fact]
    public async Task A_Device_Session_that_names_an_unknown_or_foreign_Device_is_invalid_grant()
    {
        var subject = await LinkedSubjectAsync();
        var other = Add("ana");

        Assert.Equal(GrantDenialReason.InvalidGrant,
            Denied(await Validator().ExecuteAsync(subject with { DeviceId = DeviceId.New() }, CancellationToken.None)));
        Assert.Equal(GrantDenialReason.InvalidGrant,
            Denied(await Validator().ExecuteAsync(subject with { UserId = other.Id, SecurityStamp = other.SecurityStamp }, CancellationToken.None)));
    }

    // Issue 0034 (Q64): una Sesión Device que no es la vigente del Dispositivo no sirve, aunque no esté revocada.
    [Fact]
    public async Task A_Device_Session_that_is_not_the_credential_of_the_Device_is_session_not_current()
    {
        var subject = await LinkedSubjectAsync();

        Assert.Equal(GrantDenialReason.SessionNotCurrent,
            Denied(await Validator().ExecuteAsync(subject with { Session = SessionId.New() }, CancellationToken.None)));
    }

    [Fact]
    public async Task A_Device_Session_without_a_Session_id_is_session_not_current()
    {
        var subject = await LinkedSubjectAsync();

        Assert.Equal(GrantDenialReason.SessionNotCurrent,
            Denied(await Validator().ExecuteAsync(subject with { Session = null }, CancellationToken.None)));
    }

    [Fact]
    public async Task A_Device_in_RelinkRequired_has_no_current_Session()
    {
        var subject = await LinkedSubjectAsync();
        Assert.True(_devices.Devices.Single().OnRefreshReuseDetected(subject.Session!.Value));

        Assert.Equal(GrantDenialReason.SessionNotCurrent, Denied(await Validator().ExecuteAsync(subject, CancellationToken.None)));
    }
}
