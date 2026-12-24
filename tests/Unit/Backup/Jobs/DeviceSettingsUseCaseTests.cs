using Xunit;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Devices;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0179, application layer: permissions by principal, If-Match, revoked Device and audit of the Device settings.</summary>
public sealed class DeviceSettingsUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static GetDeviceSettings Get(JobWorld w, IDeviceBackupSettingsStore s) => new(w.Support(), s, w.Scope);
    private static UpdateDeviceSettings Update(JobWorld w, IDeviceBackupSettingsStore s) => new(w.Support(), s, w.Scope);

    private static CurrentPrincipal User(Guid id, GlobalRole role) => new(PrincipalType.User, id, id, role, null, Guid.NewGuid(), SessionKind.Pwa);

    [Fact]
    public async Task Without_a_row_there_is_no_limit_and_the_version_is_zero()
    {
        var w = new JobWorld();
        var result = await Get(w, new MemoryDeviceSettings()).ExecuteAsync(w.Pwa, w.DeviceId, null, Ct);

        Assert.True(result.IsOk, result.Code);
        Assert.Equal(new DeviceSettingsView(null, 0), result.Value);
    }

    [Fact]
    public async Task The_owner_sets_the_limit_and_the_audit_has_the_old_and_new_value()
    {
        var w = new JobWorld();
        var store = new MemoryDeviceSettings();

        var first = await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, 2_097_152, 0, "1.2.3.4", Ct);
        var second = await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, null, 1, "1.2.3.4", Ct);

        Assert.True(first.IsOk, first.Code);
        Assert.Equal(new DeviceSettingsView(2_097_152, 1), first.Value);
        Assert.Equal(new DeviceSettingsView(null, 2), second.Value);
        var audit = w.Audit.Records;
        Assert.Equal([BackupAuditActions.DeviceSettingsUpdated, BackupAuditActions.DeviceSettingsUpdated], audit.Select(r => r.Action));
        Assert.All(audit, r => Assert.Equal(AuditOutcome.Succeeded, r.Outcome));
        Assert.Equal(w.DeviceId, audit[0].TargetId);
        Assert.Equal(("null", "2097152"), (audit[0].Details["old"], audit[0].Details["new"]));
        Assert.Equal(("2097152", "null"), (audit[1].Details["old"], audit[1].Details["new"]));
    }

    [Theory]
    [InlineData(null, "revision_required")]
    [InlineData(1, "revision_mismatch")]
    [InlineData(-1, "revision_mismatch")]
    public async Task A_missing_or_stale_revision_changes_nothing(int? ifMatch, string code)
    {
        var w = new JobWorld();
        var store = new MemoryDeviceSettings();
        await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, 2_097_152, 0, null, Ct);
        await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, 4_194_304, 1, null, Ct);
        w.Audit.Records.Clear();

        var result = await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, null, ifMatch, null, Ct);

        Assert.Equal(code, result.Code);
        Assert.Equal(4_194_304, store.Stored[w.DeviceId].UploadBandwidthLimitBytesPerSecond);
        Assert.Empty(w.Audit.Records);
    }

    [Fact]
    public async Task A_limit_outside_the_range_changes_nothing()
    {
        var w = new JobWorld();
        var store = new MemoryDeviceSettings();

        var result = await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, 1000, 0, null, Ct);

        Assert.Equal("invalid_bandwidth_limit", result.Code);
        Assert.Empty(store.Stored);
    }

    [Fact]
    public async Task A_managing_admin_and_a_superadmin_read_but_do_not_change()
    {
        foreach (var role in new[] { GlobalRole.Admin, GlobalRole.Superadmin })
        {
            var w = new JobWorld();
            var store = new MemoryDeviceSettings();
            var ana = User(Guid.NewGuid(), role);

            var read = await Get(w, store).ExecuteAsync(ana, w.DeviceId, null, Ct);
            var write = await Update(w, store).ExecuteAsync(ana, w.DeviceId, 2_097_152, 0, null, Ct);

            Assert.True(read.IsOk, read.Code);
            Assert.Equal("device_settings_not_manageable", write.Code);
            Assert.Empty(store.Stored);
            var record = Assert.Single(w.Audit.Records);
            Assert.Equal((BackupAuditActions.AccessDenied, AuditOutcome.Denied), (record.Action, record.Outcome));
            Assert.Equal("device_settings_not_manageable", record.Details["reason"]);
        }
    }

    [Fact]
    public async Task Somebody_else_does_not_learn_that_the_Device_exists()
    {
        var w = new JobWorld();
        var pedro = User(Guid.NewGuid(), GlobalRole.User);
        var store = new MemoryDeviceSettings();

        var read = await Get(w, store).ExecuteAsync(pedro, w.DeviceId, null, Ct);
        var write = await Update(w, store).ExecuteAsync(pedro, w.DeviceId, null, 0, null, Ct);

        Assert.Equal("device_not_found", read.Code);
        Assert.Equal("device_not_found", write.Code);
        Assert.All(w.Audit.Records, r => Assert.Equal((BackupAuditActions.AccessDenied, AuditOutcome.Denied), (r.Action, r.Outcome)));
        Assert.Equal(2, w.Audit.Records.Count);
    }

    [Fact]
    public async Task A_revoked_Device_cannot_be_changed_but_a_relink_required_one_can()
    {
        var revoked = new JobWorld { DeviceStatus = IdentityDeviceStatus.Revoked };
        var result = await Update(revoked, new MemoryDeviceSettings()).ExecuteAsync(revoked.Pwa, revoked.DeviceId, 2_097_152, 0, null, Ct);
        Assert.Equal("device_not_active", result.Code);

        var relink = new JobWorld { DeviceStatus = IdentityDeviceStatus.RelinkRequired };
        var ok = await Update(relink, new MemoryDeviceSettings()).ExecuteAsync(relink.Pwa, relink.DeviceId, 2_097_152, 0, null, Ct);
        Assert.True(ok.IsOk, ok.Code);
    }

    [Fact]
    public async Task A_concurrent_change_between_the_read_and_the_write_is_a_revision_mismatch()
    {
        var w = new JobWorld();
        var store = new MemoryDeviceSettings { LoseTheRace = true };

        var result = await Update(w, store).ExecuteAsync(w.Pwa, w.DeviceId, 2_097_152, 0, null, Ct);

        Assert.Equal("revision_mismatch", result.Code);
        Assert.Empty(w.Audit.Records);
    }
}

internal sealed class MemoryDeviceSettings : IDeviceBackupSettingsStore
{
    public Dictionary<Guid, DeviceBackupSettings> Stored { get; } = [];
    public bool LoseTheRace { get; set; }

    public Task<DeviceBackupSettings?> GetAsync(DomainDeviceId device, CancellationToken ct) => Task.FromResult(Stored.GetValueOrDefault(device.Value));

    public Task<bool> TrySaveAsync(DeviceBackupSettings next, int expectedVersion, CancellationToken ct)
    {
        if (LoseTheRace || (Stored.GetValueOrDefault(next.DeviceId.Value)?.Version ?? 0) != expectedVersion) return Task.FromResult(false);
        Stored[next.DeviceId.Value] = next;
        return Task.FromResult(true);
    }
}
