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
/// Issue 0029, application layer (ADR-0017): permissions, events and audit of <c>ListDevices</c>, <c>RenameDevice</c> and <c>RevokeDevice</c>;
/// <c>IssueDeviceLinkCode</c> with a <c>deviceId</c> and <c>RedeemDeviceLinkCode</c> with a relink code; the Device side of refresh-token
/// reuse and of <c>LastSeenAt</c>. Fakes only.
/// </summary>
public sealed partial class DeviceManagementTests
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

    private sealed class FakeDevices : IDeviceRepository
    {
        public List<Device> Devices { get; } = [];
        public Task<Device?> GetAsync(DeviceId id, CancellationToken ct) => Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Device>>(Devices.Where(d => d.UserId == userId && (includeRevoked || d.RevokedAt is null)).ToList());
        public Task AddAsync(Device device, CancellationToken ct) { Devices.Add(device); return Task.CompletedTask; }
        /// <summary>The next update loses the optimistic concurrency check, as another request changed the Device first.</summary>
        public bool ConflictOnNextUpdate { get; set; }

        public Task UpdateAsync(Device device, CancellationToken ct)
        {
            if (!ConflictOnNextUpdate) return Task.CompletedTask;
            ConflictOnNextUpdate = false;
            throw new IdentityConcurrencyException("The Device was changed by another request.");
        }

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

        /// <summary>Runs once just before the next conditional clear: the barrier of a race (issue 0135).</summary>
        public Action? BeforeNextClear { get; set; }
        public int ClearCalls { get; private set; }

        public Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct)
        {
            ClearCalls++;
            var hook = BeforeNextClear;
            BeforeNextClear = null;
            hook?.Invoke();
            return Task.FromResult(Devices.FirstOrDefault(d => d.Id == id)?.OnRefreshReuseDetected(session) ?? false);
        }

        public Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult(Devices.FirstOrDefault(d => d.Id == id)?.TouchLastSeen(at) ?? false);
    }

    private sealed class FakeCodes : IDeviceLinkCodeRepository
    {
        public List<DeviceLinkCode> Codes { get; } = [];

        public Task AddAsync(DeviceLinkCode code, CancellationToken ct)
        {
            foreach (var other in Codes.Where(c => c.UserId == code.UserId)) other.Invalidate(code.CreatedAt);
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
            foreach (var code in Codes.Where(c => c.TargetDeviceId == deviceId && c.IsValid(at))) code.Invalidate(at);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProvider : IIdentityProvider
    {
        public List<SessionId> Revoked { get; } = [];
        public List<SessionQuery> RevokedQueries { get; } = [];
        public Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(SessionQuery query, CancellationToken ct) => throw new NotSupportedException();
        public bool FailRevocations { get; set; }
        public Task<bool> RevokeSessionAsync(SessionId id, CancellationToken ct)
        {
            if (FailRevocations) throw new InvalidOperationException("authorization server down");
            Revoked.Add(id);
            return Task.FromResult(true);
        }
        public Task<int> RevokeSessionsAsync(SessionQuery query, CancellationToken ct) { RevokedQueries.Add(query); return Task.FromResult(1); }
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
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) { Published.Add(@event); return Task.CompletedTask; }
    }

    private sealed class FakeSettings : IIdentitySettings
    {
        public IdentitySettingsSnapshot Current { get; } = new();
    }

    private static readonly ClientId Agent = new("devicecloud-agent");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeUsers _users = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly FakeDevices _devices = new();
    private readonly FakeCodes _codes = new();
    private readonly FakeProvider _provider = new();
    private readonly FakeEvents _events = new();
    private readonly FakeAuditLog _audit = new();
    private readonly User _diego;
    private readonly User _lucia;
    private readonly User _admin;
    private readonly User _otherAdmin;
    private readonly User _root;

    public DeviceManagementTests()
    {
        _diego = Add("diego", GlobalRole.User);
        _lucia = Add("lucia", GlobalRole.User);
        _admin = Add("admina", GlobalRole.Admin);
        _otherAdmin = Add("adminb", GlobalRole.Admin);
        _root = Add("root", GlobalRole.Superadmin);
    }

    private User Add(string name, GlobalRole role)
    {
        var user = User.Create(UserId.New(), UserName.Create(name), "Persona " + name, role, null, _clock.GetUtcNow());
        user.Activate(_clock.GetUtcNow());
        _users.Users[user.Id.Value] = user;
        return user;
    }

    private Device AddDevice(User owner, string name = "Portátil", DevicePlatform platform = DevicePlatform.Linux, bool active = true)
    {
        var device = active
            ? Device.Link(DeviceId.New(), owner.Id, name, platform, SessionId.New(), _clock.GetUtcNow())
            : Device.Register(DeviceId.New(), owner.Id, name, platform, _clock.GetUtcNow());
        _devices.Devices.Add(device);
        return device;
    }

    private ListDevices List() => new(_users, _devices, _audit, _clock, _scope);
    private RenameDevice Rename() => new(_users, _devices, _audit, _clock, _scope);
    private RevokeDevice Revoke() => new(_users, _devices, _codes, _provider, _events, _audit, _clock, _scope);
    private ForceDeviceRelink ForceRelink() => new(_users, _devices, _provider, _audit, _clock);
    private IssueDeviceLinkCode Issuer() => new(_users, _codes, _devices, new FakeSettings(), _audit, _clock);
    private RedeemDeviceLinkCode Redeemer() => new(_users, _codes, _devices, _clock);
    private CompleteDeviceLink Completer() => new(_devices, _events, _audit, _clock);
    private IdentityGrantService Grants() => new(null!, new ValidateSession(_users, _devices, new FakeClientGrants(), _clock), Redeemer(), Completer(), _devices, _provider, _audit, _clock, new FakeClientGrants());

    private static SessionSubject Subject(User user, Device device) =>
        new(user.Id, user.Role, SessionKind.Device, device.Id, Agent, user.SecurityStamp);

    // ---- ListDevices ----

    // Escenario: listar los propios Dispositivos
    [Fact]
    public async Task The_owner_lists_the_active_Devices_and_with_includeRevoked_also_the_revoked_ones()
    {
        var portatil = AddDevice(_diego, "Portátil");
        var viejo = AddDevice(_diego, "Viejo");
        viejo.Revoke(_diego.Id, _clock.GetUtcNow());
        AddDevice(_lucia, "De lucia");

        var active = await List().ExecuteAsync(_diego.Id.Value, null, false, null, CancellationToken.None);
        var all = await List().ExecuteAsync(_diego.Id.Value, null, true, null, CancellationToken.None);

        Assert.Equal([portatil.Id.Value], active.Devices!.Select(d => d.Id));
        Assert.Equal(2, all.Devices!.Count);
        var summary = active.Devices!.Single();
        Assert.Equal("active", summary.Status);
        Assert.Equal("linux", summary.Platform);
        Assert.Equal(_diego.Id.Value, summary.UserId);
        Assert.Equal("revoked", all.Devices!.Single(d => d.Id == viejo.Id.Value).Status);
    }

    [Fact]
    public async Task A_Device_without_credential_is_listed_as_relink_required()
    {
        AddDevice(_diego, active: false);

        var result = await List().ExecuteAsync(_diego.Id.Value, null, false, null, CancellationToken.None);

        Assert.Equal("relink_required", Assert.Single(result.Devices!).Status);
    }

    [Fact]
    public async Task A_user_listing_the_Devices_of_someone_else_gets_user_not_manageable_and_it_is_audited()
    {
        AddDevice(_diego);

        var result = await List().ExecuteAsync(_lucia.Id.Value, _diego.Id.Value, false, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task An_admin_cannot_list_the_Devices_of_another_admin()
    {
        AddDevice(_otherAdmin);

        var result = await List().ExecuteAsync(_admin.Id.Value, _otherAdmin.Id.Value, false, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    // Issue 0080: Dispositivos de un usuario no asignado
    [Fact]
    public async Task An_admin_listing_or_revoking_the_Devices_of_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        var device = AddDevice(_diego);
        _scope.Restrict();

        var list = await List().ExecuteAsync(_admin.Id.Value, _diego.Id.Value, false, "192.0.2.1", CancellationToken.None);
        var revoke = await Revoke().ExecuteAsync(_admin.Id.Value, device.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, list.ErrorCode);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, revoke.ErrorCode);
        Assert.Null(list.Devices);
        Assert.Null(device.RevokedAt);
        Assert.Equal(2, _audit.Records.Count(r => r.Action == IdentityAuditActions.AccessDenied));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task An_admin_lists_the_Devices_of_a_user_and_a_superadmin_those_of_anyone(string actor)
    {
        AddDevice(_diego);
        AddDevice(_otherAdmin);
        var caller = actor == "admin" ? _admin : _root;

        var ofUser = await List().ExecuteAsync(caller.Id.Value, _diego.Id.Value, false, null, CancellationToken.None);

        Assert.Single(ofUser.Devices!);
        if (actor == "superadmin")
            Assert.Single((await List().ExecuteAsync(caller.Id.Value, _otherAdmin.Id.Value, false, null, CancellationToken.None)).Devices!);
    }

    // ---- RenameDevice ----

    [Fact]
    public async Task The_owner_renames_a_Device_and_an_invalid_name_is_invalid_device_name()
    {
        var device = AddDevice(_diego);

        var ok = await Rename().ExecuteAsync(_diego.Id.Value, device.Id.Value, "  Cocina ", null, CancellationToken.None);
        var tooLong = await Rename().ExecuteAsync(_diego.Id.Value, device.Id.Value, new string('n', 65), null, CancellationToken.None);
        var blank = await Rename().ExecuteAsync(_diego.Id.Value, device.Id.Value, "  ", null, CancellationToken.None);

        Assert.True(ok.Succeeded);
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, tooLong.ErrorCode);
        Assert.Equal(IdentityErrorCodes.InvalidDeviceName, blank.ErrorCode);
        Assert.Equal("Cocina", device.Name);
    }

    [Fact]
    public async Task Renaming_an_unknown_or_foreign_Device_is_device_not_found_for_a_user()
    {
        var foreign = AddDevice(_diego);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, (await Rename().ExecuteAsync(_lucia.Id.Value, foreign.Id.Value, "X", null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.DeviceNotFound, (await Rename().ExecuteAsync(_lucia.Id.Value, Guid.NewGuid(), "X", null, CancellationToken.None)).ErrorCode);
        Assert.Equal("Portátil", foreign.Name);
    }

    [Fact]
    public async Task An_admin_renames_the_Device_of_a_user_but_not_the_one_of_another_admin()
    {
        var ofUser = AddDevice(_diego);
        var ofAdmin = AddDevice(_otherAdmin, "Del admin");

        Assert.True((await Rename().ExecuteAsync(_admin.Id.Value, ofUser.Id.Value, "Renombrado", null, CancellationToken.None)).Succeeded);
        Assert.Equal(IdentityErrorCodes.UserNotManageable, (await Rename().ExecuteAsync(_admin.Id.Value, ofAdmin.Id.Value, "X", null, CancellationToken.None)).ErrorCode);
        Assert.Equal("Renombrado", ofUser.Name);
        Assert.Equal("Del admin", ofAdmin.Name);
    }

    // Final review of E1: two renames at once; the one that loses answers 409 instead of failing with 500.
    [Fact]
    public async Task A_rename_that_loses_a_concurrent_update_is_concurrent_update()
    {
        var device = AddDevice(_diego);
        _devices.ConflictOnNextUpdate = true;

        var result = await Rename().ExecuteAsync(_diego.Id.Value, device.Id.Value, "Cocina", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.ConcurrentUpdate, result.ErrorCode);
    }

    // ---- RevokeDevice ----

    // Escenario: revocar un Dispositivo
    [Fact]
    public async Task The_owner_revokes_the_Device_its_Session_and_relink_code_are_cut_the_event_is_published_and_it_is_audited()
    {
        var device = AddDevice(_diego);
        _codes.Codes.Add(DeviceLinkCode.Issue(DeviceLinkCodeId.New(), _diego.Id, LinkCodeFormat.Hash(LinkCodeFormat.Generate()), _clock.GetUtcNow(),
            TimeSpan.FromMinutes(10), device.Id));

        var result = await Revoke().ExecuteAsync(_diego.Id.Value, device.Id.Value, "192.0.2.9", CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.Equal(_diego.Id, device.RevokedByUserId);
        Assert.Equal(_clock.GetUtcNow(), device.RevokedAt);
        Assert.Equal(device.Id, Assert.Single(_provider.RevokedQueries).DeviceId);
        Assert.False(_codes.Codes.Single().IsValid(_clock.GetUtcNow()));
        Assert.Equal(new DeviceRevoked(device.Id.Value, _diego.Id.Value), Assert.Single(_events.Published));
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceRevoked, record.Action);
        Assert.Equal(device.Id.Value, record.TargetId);
        Assert.Equal(_diego.Id.Value, record.Principal.Id);
    }

    // Escenario: revocar dos veces
    [Fact]
    public async Task Revoking_twice_is_device_already_revoked_and_publishes_nothing_more()
    {
        var device = AddDevice(_diego);
        await Revoke().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);
        _events.Published.Clear();
        _audit.Records.Clear();

        var again = await Revoke().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceAlreadyRevoked, again.ErrorCode);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    // Escenario: revocar un Dispositivo ajeno sin permiso
    [Fact]
    public async Task A_user_revoking_the_Device_of_someone_else_gets_device_not_found_and_access_denied_is_audited()
    {
        var device = AddDevice(_diego);

        var result = await Revoke().ExecuteAsync(_lucia.Id.Value, device.Id.Value, "192.0.2.9", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, result.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(_lucia.Id.Value, record.Principal.Id);
        Assert.Empty(_events.Published);
        Assert.Empty(_provider.RevokedQueries);
    }

    [Fact]
    public async Task A_missing_Device_is_device_not_found()
    {
        Assert.Equal(IdentityErrorCodes.DeviceNotFound, (await Revoke().ExecuteAsync(_diego.Id.Value, Guid.NewGuid(), null, CancellationToken.None)).ErrorCode);
    }

    // Escenario: un admin revoca el Dispositivo de un user
    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task An_admin_revokes_the_Device_of_a_user_and_a_superadmin_that_of_an_admin(string actor)
    {
        var device = AddDevice(actor == "admin" ? _diego : _otherAdmin);
        var caller = actor == "admin" ? _admin : _root;

        var result = await Revoke().ExecuteAsync(caller.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(caller.Id, device.RevokedByUserId);
        Assert.Equal(caller.Id.Value, Assert.Single(_audit.Records).Principal.Id);
    }

    [Fact]
    public async Task An_admin_cannot_revoke_the_Device_of_another_admin_user_not_manageable_and_it_is_audited()
    {
        var device = AddDevice(_otherAdmin);

        var result = await Revoke().ExecuteAsync(_admin.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.UserNotManageable, result.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task A_Device_in_relink_required_can_be_revoked_too()
    {
        var device = AddDevice(_diego, active: false);

        Assert.True((await Revoke().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None)).Succeeded);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
    }

    // ---- relink codes: IssueDeviceLinkCode with deviceId ----

    // Escenario: revincular reutiliza el mismo Device (Q34)
    [Fact]
    public async Task The_owner_gets_a_relink_code_for_a_Device_in_relink_required_and_the_result_names_the_Device()
    {
        var device = AddDevice(_diego, active: false);

        var result = await Issuer().ExecuteAsync(_diego.Id.Value, device.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(device.Id.Value, result.DeviceId);
        var stored = Assert.Single(_codes.Codes);
        Assert.Equal(device.Id, stored.TargetDeviceId);
        Assert.Equal(_diego.Id, stored.UserId);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceLinkCodeIssued, record.Action);
        Assert.Equal(device.Id.Value, record.TargetId);
        Assert.DoesNotContain(record.Details.Values, v => v.Contains(result.Code!.Replace("-", ""), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_code_for_a_new_Device_has_no_deviceId_in_its_result()
    {
        var result = await Issuer().ExecuteAsync(_diego.Id.Value, null, CancellationToken.None);

        Assert.Null(result.DeviceId);
    }

    // Escenario: código de revinculación para un Device inexistente
    [Fact]
    public async Task A_relink_code_for_an_unknown_Device_is_device_not_found_and_no_code_is_created()
    {
        var result = await Issuer().ExecuteAsync(_diego.Id.Value, Guid.NewGuid(), null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, result.ErrorCode);
        Assert.Empty(_codes.Codes);
    }

    // Escenario: código de revinculación para un Device que no está en relink_required
    [Fact]
    public async Task A_relink_code_for_an_active_or_a_revoked_Device_is_device_not_relink_required()
    {
        var active = AddDevice(_diego);
        var revoked = AddDevice(_diego, "Viejo");
        revoked.Revoke(_diego.Id, _clock.GetUtcNow());

        Assert.Equal(IdentityErrorCodes.DeviceNotRelinkRequired, (await Issuer().ExecuteAsync(_diego.Id.Value, active.Id.Value, null, CancellationToken.None)).ErrorCode);
        Assert.Equal(IdentityErrorCodes.DeviceNotRelinkRequired, (await Issuer().ExecuteAsync(_diego.Id.Value, revoked.Id.Value, null, CancellationToken.None)).ErrorCode);
        Assert.Empty(_codes.Codes);
    }

    // Escenario: código de revinculación para un Device de otro usuario
    [Theory]
    [InlineData("lucia")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task Only_the_owner_gets_a_relink_code_everyone_else_gets_device_not_found_and_access_denied_is_audited(string actor)
    {
        var device = AddDevice(_diego, active: false);
        var caller = actor switch { "lucia" => _lucia, "admin" => _admin, _ => _root };

        var result = await Issuer().ExecuteAsync(caller.Id.Value, device.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, result.ErrorCode);
        Assert.Empty(_codes.Codes);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, record.Action);
        Assert.Equal(caller.Id.Value, record.Principal.Id);
    }

    // ---- relink codes: RedeemDeviceLinkCode ----

    private async Task<string> RelinkCodeAsync(Device device)
    {
        var result = await Issuer().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);
        Assert.True(result.Succeeded, result.ErrorCode);
        _audit.Records.Clear();
        return result.Code!;
    }

    private Task<GrantDecision> RedeemAsync(string code, string? name = "Otro nombre", string? platform = "linux") =>
        Redeemer().ExecuteAsync(new DeviceLinkRedemption(code, name, platform, Agent, "198.51.100.4"), CancellationToken.None);

    // Escenario: revincular reutiliza el mismo Device (Q34)
    [Fact]
    public async Task Redeeming_a_relink_code_grants_the_same_Device_ignores_the_name_and_creates_no_new_one()
    {
        var device = AddDevice(_diego, "Portátil", DevicePlatform.Linux, active: false);
        var code = await RelinkCodeAsync(device);

        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(code));

        Assert.True(granted.Relinked);
        Assert.Equal(device.Id, granted.Subject.DeviceId);
        Assert.Equal(_diego.Id, granted.Subject.UserId);
        Assert.Equal(SessionKind.Device, granted.Subject.Kind);
        Assert.Single(_devices.Devices);
        Assert.Equal("Portátil", device.Name);
        Assert.Equal(device.Id, _codes.Codes.Single().RedeemedDeviceId);
    }

    [Fact]
    public async Task Completing_a_relink_sets_the_same_Device_credential_and_RelinkedAt_audits_relinked_and_does_not_publish_DeviceLinked()
    {
        var device = AddDevice(_diego, active: false);
        var granted = Assert.IsType<GrantDecision.Granted>(await RedeemAsync(await RelinkCodeAsync(device)));
        var session = SessionId.New();

        var ok = await Grants().OnDeviceSessionIssuedAsync(device.Id, session, granted.Relinked, "198.51.100.4", CancellationToken.None);

        Assert.True(ok);
        Assert.Equal(session, device.CredentialId);
        Assert.Equal(_clock.GetUtcNow(), device.RelinkedAt);
        Assert.Equal(DeviceStatus.Active, device.Status);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceRelinked, record.Action);
        Assert.Equal(device.Id.Value, record.TargetId);
        Assert.Equal(_diego.Id.Value, record.Principal.OnBehalfOfUserId);
        Assert.Empty(_events.Published);
    }

    // Escenario: dos canjes de revinculación a la vez (Q64)
    [Fact]
    public async Task Only_one_Session_becomes_the_credential_when_two_relink_exchanges_complete_for_the_same_Device()
    {
        var device = AddDevice(_diego, active: false);
        var first = SessionId.New();
        var second = SessionId.New();

        Assert.True(await Grants().OnDeviceSessionIssuedAsync(device.Id, first, true, null, CancellationToken.None));
        Assert.False(await Grants().OnDeviceSessionIssuedAsync(device.Id, second, true, null, CancellationToken.None));

        Assert.Equal(first, device.CredentialId);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.DeviceRelinked);
    }

    // Escenario: el Device cambia de estado antes del canje
    [Fact]
    public async Task A_relink_code_of_a_Device_revoked_meanwhile_is_invalid_grant_and_the_Device_stays_revoked()
    {
        var device = AddDevice(_diego, active: false);
        var code = await RelinkCodeAsync(device);
        await Revoke().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(GrantDenialReason.InvalidGrant, Assert.IsType<GrantDecision.Denied>(await RedeemAsync(code)).Reason);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
    }

    [Fact]
    public async Task A_relink_code_of_a_Device_that_is_active_again_is_invalid_grant_and_the_code_is_not_consumed()
    {
        var device = AddDevice(_diego, active: false);
        var code = await RelinkCodeAsync(device);
        device.Relink(SessionId.New(), _clock.GetUtcNow());

        Assert.Equal(GrantDenialReason.InvalidGrant, Assert.IsType<GrantDecision.Denied>(await RedeemAsync(code)).Reason);
        Assert.Null(_codes.Codes.Single().RedeemedAt);
    }

    // Escenario: revinculación con otra plataforma
    [Fact]
    public async Task A_relink_code_redeemed_with_another_platform_is_invalid_grant_and_the_code_stays_valid()
    {
        var device = AddDevice(_diego, "Portátil", DevicePlatform.Linux, active: false);
        var code = await RelinkCodeAsync(device);

        Assert.Equal(GrantDenialReason.InvalidGrant, Assert.IsType<GrantDecision.Denied>(await RedeemAsync(code, platform: "windows")).Reason);

        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.True(_codes.Codes.Single().IsValid(_clock.GetUtcNow()));
        Assert.IsType<GrantDecision.Granted>(await RedeemAsync(code, platform: "linux"));
    }

    [Fact]
    public async Task An_invalid_platform_is_still_invalid_request_for_a_relink_code()
    {
        var device = AddDevice(_diego, active: false);
        var code = await RelinkCodeAsync(device);

        Assert.Equal(GrantDenialReason.InvalidRequest, Assert.IsType<GrantDecision.Denied>(await RedeemAsync(code, platform: "ios")).Reason);
        Assert.True(_codes.Codes.Single().IsValid(_clock.GetUtcNow()));
    }

    [Fact]
    public async Task A_relink_code_whose_user_is_no_longer_active_is_invalid_grant()
    {
        var device = AddDevice(_diego, active: false);
        var code = await RelinkCodeAsync(device);
        _diego.Deactivate(_diego.Id, _clock.GetUtcNow());

        Assert.Equal(GrantDenialReason.InvalidGrant, Assert.IsType<GrantDecision.Denied>(await RedeemAsync(code)).Reason);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
    }

    // ---- reuse of a refresh token of a Device (Q34, Q64) ----

    // Escenario: reutilización de la credencial
    [Fact]
    public async Task Reuse_on_the_current_Session_of_a_Device_drops_its_credential_and_leaves_it_in_relink_required()
    {
        var device = AddDevice(_diego);
        var session = device.CredentialId!.Value;

        await Grants().OnRefreshTokenReuseDetectedAsync(session, Subject(_diego, device), CancellationToken.None);

        Assert.Null(device.CredentialId);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.Equal([session], _provider.Revoked);
        Assert.Equal(IdentityAuditActions.SessionReuseDetected, Assert.Single(_audit.Records).Action);
    }

    // Escenario: un token de la familia antigua no afecta al Dispositivo revinculado (Q64)
    [Fact]
    public async Task Reuse_on_an_old_Session_keeps_the_relinked_Device_active_and_audits_it()
    {
        var device = AddDevice(_diego);
        var oldSession = device.CredentialId!.Value;
        await Grants().OnRefreshTokenReuseDetectedAsync(oldSession, Subject(_diego, device), CancellationToken.None);
        var current = SessionId.New();
        device.Relink(current, _clock.GetUtcNow());
        _audit.Records.Clear();
        _provider.Revoked.Clear();

        await Grants().OnRefreshTokenReuseDetectedAsync(oldSession, Subject(_diego, device), CancellationToken.None);

        Assert.Equal(current, device.CredentialId);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal([oldSession], _provider.Revoked);
        Assert.Equal(IdentityAuditActions.SessionReuseDetected, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task Reuse_on_a_revoked_Device_does_not_change_it()
    {
        var device = AddDevice(_diego);
        var session = device.CredentialId!.Value;
        device.Revoke(_diego.Id, _clock.GetUtcNow());

        await Grants().OnRefreshTokenReuseDetectedAsync(session, Subject(_diego, device), CancellationToken.None);

        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.Equal(session, device.CredentialId);
    }

    // ---- LastSeenAt ----

    // Escenario: refresh rotatorio de un Dispositivo
    [Fact]
    public async Task Refreshing_a_Device_Session_updates_LastSeenAt_at_most_once_a_minute()
    {
        var device = AddDevice(_diego);
        var subject = Subject(_diego, device);

        await Grants().OnSessionRefreshedAsync(subject, CancellationToken.None);
        var first = device.LastSeenAt;
        _clock.Advance(TimeSpan.FromSeconds(30));
        await Grants().OnSessionRefreshedAsync(subject, CancellationToken.None);
        Assert.Equal(first, device.LastSeenAt);
        _clock.Advance(TimeSpan.FromSeconds(31));
        await Grants().OnSessionRefreshedAsync(subject, CancellationToken.None);

        Assert.Equal(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), first);
        Assert.Equal(_clock.GetUtcNow(), device.LastSeenAt);
    }

    [Fact]
    public async Task Refreshing_a_Session_that_is_not_a_Device_touches_nothing()
    {
        var device = AddDevice(_diego);

        await Grants().OnSessionRefreshedAsync(Subject(_diego, device) with { Kind = SessionKind.Pwa, DeviceId = null }, CancellationToken.None);

        Assert.Null(device.LastSeenAt);
    }

    // ---- ForceDeviceRelink (issue 0135, Q69) ----

    // Escenario: forzar la revinculación de un Dispositivo que no llegó a conectarse
    [Fact]
    public async Task The_owner_forces_relink_the_Device_moves_to_relink_required_only_its_Session_is_revoked_and_it_is_audited()
    {
        var device = AddDevice(_diego);
        var session = device.CredentialId!.Value;

        var result = await ForceRelink().ExecuteAsync(_diego.Id.Value, device.Id.Value, "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.Equal([session], _provider.Revoked);
        Assert.Empty(_provider.RevokedQueries);
        Assert.Empty(_events.Published);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceRelinkForced, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(device.Id.Value, record.TargetId);
        Assert.Equal(AuditPrincipal.User(_diego.Id.Value), record.Principal);
        Assert.Equal("192.0.2.1", record.SourceAddress);
    }

    // Escenario: permiso denegado al admin gestor y al superadmin
    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task An_admin_or_the_superadmin_forcing_relink_gets_device_not_found_audited_and_the_Device_stays_active(string actor)
    {
        var device = AddDevice(_diego);
        var caller = actor == "admin" ? _admin : _root;

        var result = await ForceRelink().ExecuteAsync(caller.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, result.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Empty(_provider.Revoked);
        Assert.Equal(0, _devices.ClearCalls);
        var denied = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, denied.Action);
        Assert.Equal(device.Id.Value, denied.TargetId);
    }

    // Escenario: permiso denegado a otro usuario
    [Fact]
    public async Task Another_user_forcing_relink_gets_device_not_found_and_it_is_audited()
    {
        var device = AddDevice(_diego);

        var result = await ForceRelink().ExecuteAsync(_lucia.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, result.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(IdentityAuditActions.AccessDenied, Assert.Single(_audit.Records).Action);
    }

    [Fact]
    public async Task An_unknown_Device_is_device_not_found_and_an_inactive_actor_is_insufficient_role()
    {
        var device = AddDevice(_diego);

        var unknown = await ForceRelink().ExecuteAsync(_diego.Id.Value, Guid.NewGuid(), null, CancellationToken.None);
        var nobody = await ForceRelink().ExecuteAsync(Guid.NewGuid(), device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotFound, unknown.ErrorCode);
        Assert.Equal(IdentityErrorCodes.InsufficientRole, nobody.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.DeviceRelinkForced);
    }

    // Escenario: Dispositivo ya en relink_required o revocado
    [Fact]
    public async Task A_Device_in_relink_required_or_revoked_is_device_not_active_and_nothing_is_audited_as_forced()
    {
        var waiting = AddDevice(_diego, active: false);
        var revoked = AddDevice(_diego, "Viejo");
        revoked.Revoke(_diego.Id, _clock.GetUtcNow());

        var first = await ForceRelink().ExecuteAsync(_diego.Id.Value, waiting.Id.Value, null, CancellationToken.None);
        var second = await ForceRelink().ExecuteAsync(_diego.Id.Value, revoked.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotActive, first.ErrorCode);
        Assert.Equal(IdentityErrorCodes.DeviceNotActive, second.ErrorCode);
        Assert.Empty(_provider.Revoked);
        Assert.Empty(_audit.Records);
    }

    // Escenario: carrera con una reutilización detectada
    [Fact]
    public async Task A_reuse_detected_between_the_read_and_the_conditional_update_is_device_not_active_and_revokes_nothing()
    {
        var device = AddDevice(_diego);
        var session = device.CredentialId!.Value;
        _devices.BeforeNextClear = () => Assert.True(device.OnRefreshReuseDetected(session));

        var result = await ForceRelink().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotActive, result.ErrorCode);
        Assert.Equal(1, _devices.ClearCalls);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.Empty(_provider.Revoked);
        Assert.DoesNotContain(_audit.Records, r => r.Action == IdentityAuditActions.DeviceRelinkForced);
    }

    [Fact]
    public async Task A_relink_between_the_read_and_the_update_keeps_the_new_Session_untouched()
    {
        var device = AddDevice(_diego);
        var session = device.CredentialId!.Value;
        var fresh = SessionId.New();
        _devices.BeforeNextClear = () =>
        {
            device.OnRefreshReuseDetected(session);
            device.Relink(fresh, _clock.GetUtcNow());
        };

        var result = await ForceRelink().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotActive, result.ErrorCode);
        Assert.Equal(fresh, device.CredentialId);
        Assert.Empty(_provider.Revoked);
    }

    [Fact]
    public async Task If_revoking_the_Session_fails_the_Device_is_still_relink_required_the_failure_is_audited_and_it_succeeds()
    {
        var device = AddDevice(_diego);
        _provider.FailRevocations = true;

        var result = await ForceRelink().ExecuteAsync(_diego.Id.Value, device.Id.Value, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        var failed = Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.SessionRevocationFailed);
        Assert.Equal(AuditOutcome.Failed, failed.Outcome);
        Assert.Equal("relink_forced", failed.Details!["reason"]);
        Assert.Single(_audit.Records, r => r.Action == IdentityAuditActions.DeviceRelinkForced);
    }
}
