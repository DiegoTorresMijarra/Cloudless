using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Application.Devices;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using SessionKind = DeviceCloud.Identity.Contracts.SessionKind;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>
/// Issue 0182, application layer (ADR-0017): <c>ReleaseOwnDeviceCredential</c>, <c>RevokeOwnDevice</c> and the Device Session rule of
/// <c>POST /api/devices/me/unlink</c> (identity.md 13.1). Fakes only.
/// </summary>
public sealed partial class DeviceManagementTests
{
    private ReleaseOwnDeviceCredential Release() => new(_devices, _provider, _audit, _clock);
    private RevokeOwnDevice RevokeOwn() => new(_devices, _codes, _provider, _events, _audit, _clock);

    private static CurrentPrincipal AsDevice(Device device, SessionId session) =>
        new(PrincipalType.Device, device.Id.Value, device.UserId.Value, DeviceCloud.Identity.Contracts.GlobalRole.User, null,
            session.Value, SessionKind.Device);

    private static CurrentPrincipal AsDevice(Device device) => AsDevice(device, device.CredentialId!.Value);

    private void AssertUnlinkedAudit(Device device, string revoke)
    {
        var record = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.DeviceUnlinked, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.Device(device.Id.Value, device.UserId.Value), record.Principal);
        Assert.Equal(device.Id.Value, record.TargetId);
        Assert.Equal(revoke, record.Details!["revoke"]);
        Assert.Equal("192.0.2.1", record.SourceAddress);
    }

    // Escenario: desvincular conservando el Dispositivo
    [Fact]
    public async Task Unlink_keeping_the_Device_moves_it_to_relink_required_revokes_only_its_Session_and_audits_without_events()
    {
        var device = AddDevice(_lucia);
        var session = device.CredentialId!.Value;

        var result = await Release().ExecuteAsync(AsDevice(device), "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(DeviceStatus.RelinkRequired, device.Status);
        Assert.Equal([session], _provider.Revoked);
        Assert.Empty(_provider.RevokedQueries);
        Assert.Empty(_events.Published);
        AssertUnlinkedAudit(device, "false");
    }

    // Escenario: desvincular revocando
    [Fact]
    public async Task Unlink_revoking_revokes_the_Device_by_itself_invalidates_its_relink_code_publishes_DeviceRevoked_and_audits()
    {
        var device = AddDevice(_lucia);
        var code = DeviceLinkCode.Issue(DeviceLinkCodeId.New(), _lucia.Id, LinkCodeFormat.Hash(LinkCodeFormat.Generate()), _clock.GetUtcNow(),
            TimeSpan.FromMinutes(10), device.Id);
        _codes.Codes.Add(code);

        var result = await RevokeOwn().ExecuteAsync(AsDevice(device), "192.0.2.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.Null(device.RevokedByUserId);
        var query = Assert.Single(_provider.RevokedQueries);
        Assert.Equal(device.Id, query.DeviceId);
        Assert.False(code.IsValid(_clock.GetUtcNow()));
        Assert.Equal(new DeviceRevoked(device.Id.Value, _lucia.Id.Value), Assert.Single(_events.Published));
        AssertUnlinkedAudit(device, "true");
    }

    // Escenario: la actualización condicional no afecta a filas
    [Fact]
    public async Task Unlink_keeping_answers_device_not_active_when_the_conditional_update_changes_no_row()
    {
        var device = AddDevice(_lucia);
        var principal = AsDevice(device);
        var session = device.CredentialId!.Value;
        _devices.BeforeNextClear = () => device.OnRefreshReuseDetected(session);

        var result = await Release().ExecuteAsync(principal, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotActive, result.ErrorCode);
        Assert.Empty(_provider.Revoked);
        Assert.Empty(_audit.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unlink_with_a_Session_that_is_not_the_credential_of_the_Device_changes_nothing(bool revoke)
    {
        var device = AddDevice(_lucia);
        var credential = device.CredentialId;
        var stale = AsDevice(device, SessionId.New());

        var result = revoke
            ? await RevokeOwn().ExecuteAsync(stale, null, CancellationToken.None)
            : await Release().ExecuteAsync(stale, null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceNotActive, result.ErrorCode);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(credential, device.CredentialId);
        Assert.Empty(_provider.Revoked);
        Assert.Empty(_provider.RevokedQueries);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task Unlink_revoking_answers_concurrent_update_when_the_Device_changed_in_between()
    {
        var device = AddDevice(_lucia);
        _devices.ConflictOnNextUpdate = true;

        var result = await RevokeOwn().ExecuteAsync(AsDevice(device), null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.ConcurrentUpdate, result.ErrorCode);
        Assert.Empty(_events.Published);
        Assert.Empty(_audit.Records);
    }

    // Escenario: solo su propio Dispositivo
    [Fact]
    public async Task Unlink_only_changes_the_Device_of_the_Session()
    {
        var phone = AddDevice(_lucia, "Móvil");
        var laptop = AddDevice(_lucia);

        Assert.True((await Release().ExecuteAsync(AsDevice(phone), null, CancellationToken.None)).Succeeded);

        Assert.Equal(DeviceStatus.RelinkRequired, phone.Status);
        Assert.Equal(DeviceStatus.Active, laptop.Status);
    }

    [Fact]
    public async Task A_failed_revocation_of_the_Session_is_audited_and_does_not_undo_the_unlink()
    {
        var device = AddDevice(_lucia);
        _provider.FailRevocations = true;

        var result = await Release().ExecuteAsync(AsDevice(device), null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal([IdentityAuditActions.SessionRevocationFailed, IdentityAuditActions.DeviceUnlinked], _audit.Records.Select(r => r.Action));
        Assert.Equal(AuditOutcome.Failed, _audit.Records[0].Outcome);
    }

    // Escenario: permiso denegado a una Sesión Pwa (y a un Token o una Sesión OAuthClient)
    [Theory]
    [InlineData(PrincipalType.User, SessionKind.Pwa)]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    [InlineData(PrincipalType.Token, null)]
    public async Task Only_a_Device_Session_passes_the_rest_get_device_session_required_and_are_audited_as_denied(PrincipalType type, SessionKind? kind)
    {
        var principal = new CurrentPrincipal(type, type == PrincipalType.Token ? Guid.NewGuid() : _lucia.Id.Value, _lucia.Id.Value,
            DeviceCloud.Identity.Contracts.GlobalRole.User, null, kind is null ? null : Guid.NewGuid(), kind);

        var code = await new CheckOwnDeviceSession(_audit, _clock).ExecuteAsync(principal, "device.unlink", null, CancellationToken.None);

        Assert.Equal(IdentityErrorCodes.DeviceSessionRequired, code);
        var denied = Assert.Single(_audit.Records);
        Assert.Equal(IdentityAuditActions.AccessDenied, denied.Action);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal("device_session_required", denied.Details!["reason"]);
        Assert.Equal("device.unlink", denied.Details["operation"]);
    }

    [Fact]
    public async Task A_Device_Session_passes_without_audit()
    {
        var device = AddDevice(_lucia);

        Assert.Null(await new CheckOwnDeviceSession(_audit, _clock).ExecuteAsync(AsDevice(device), "device.unlink", null, CancellationToken.None));
        Assert.Empty(_audit.Records);
    }
}
