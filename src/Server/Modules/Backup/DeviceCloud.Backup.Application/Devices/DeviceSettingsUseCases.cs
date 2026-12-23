using System.Globalization;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DomainDeviceId = DeviceCloud.Backup.Domain.DeviceId;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Backup.Application.Devices;

public sealed record DeviceSettingsView(long? UploadBandwidthLimitBytesPerSecond, int Version);

/// <summary>Issue 0179: the settings of a Device, for its owner, a superadmin or an admin who manages the owner.</summary>
public sealed class GetDeviceSettings(JobSupport support, IDeviceBackupSettingsStore settings, IAdministrationScope scope)
{
    private const string Operation = "backup.devices.settings.get";

    public async Task<JobOutcome<DeviceSettingsView>> ExecuteAsync(CurrentPrincipal principal, Guid deviceId, string? sourceAddress, CancellationToken ct)
    {
        var (_, code) = await support.LoadViewableDeviceAsync(principal, scope, deviceId, Operation, sourceAddress, ct);
        if (code is not null) return JobOutcome.Fail<DeviceSettingsView>(code);
        var stored = await settings.GetAsync(new DomainDeviceId(deviceId), ct);
        return JobOutcome.Ok(new DeviceSettingsView(stored?.UploadBandwidthLimitBytesPerSecond, stored?.Version ?? 0));
    }
}

/// <summary>Issue 0179: only the owner changes the settings of their Device.</summary>
public sealed class UpdateDeviceSettings(JobSupport support, IDeviceBackupSettingsStore settings, IAdministrationScope scope)
{
    private const string Operation = "backup.devices.settings.update";

    public async Task<JobOutcome<DeviceSettingsView>> ExecuteAsync(CurrentPrincipal principal, Guid deviceId, long? uploadBandwidthLimitBytesPerSecond,
        int? ifMatch, string? sourceAddress, CancellationToken ct)
    {
        var (device, code) = await support.LoadViewableDeviceAsync(principal, scope, deviceId, Operation, sourceAddress, ct);
        if (code is not null) return JobOutcome.Fail<DeviceSettingsView>(code);
        if (device!.UserId != principal.UserId)
        {
            await support.DeniedAsync(principal, Operation, JobErrorCodes.DeviceSettingsNotManageable, null, deviceId, sourceAddress, ct);
            return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.DeviceSettingsNotManageable);
        }
        if (device.Status == IdentityDeviceStatus.Revoked) return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.DeviceNotActive);
        if (ifMatch is not { } expected) return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.RevisionRequired);
        if (!DeviceBackupSettings.IsValidUploadLimit(uploadBandwidthLimitBytesPerSecond))
            return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.InvalidBandwidthLimit);

        var stored = await settings.GetAsync(new DomainDeviceId(deviceId), ct);
        if ((stored?.Version ?? 0) != expected) return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.RevisionMismatch);
        // Read before writing: the store may hand out the same instance it is about to overwrite.
        var old = stored?.UploadBandwidthLimitBytesPerSecond;
        var next = new DeviceBackupSettings
        {
            DeviceId = new DomainDeviceId(deviceId),
            UserId = new DomainUserId(device.UserId),
            UploadBandwidthLimitBytesPerSecond = uploadBandwidthLimitBytesPerSecond,
            Version = expected + 1,
            UpdatedAt = support.Now,
            UpdatedByUserId = new DomainUserId(principal.UserId),
        };
        if (!await settings.TrySaveAsync(next, expected, ct)) return JobOutcome.Fail<DeviceSettingsView>(JobErrorCodes.RevisionMismatch);

        await support.DeviceSettingsAuditAsync(principal, deviceId, Text(old), Text(uploadBandwidthLimitBytesPerSecond), sourceAddress, ct);
        return JobOutcome.Ok(new DeviceSettingsView(next.UploadBandwidthLimitBytesPerSecond, next.Version));
    }

    private static string Text(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "null";
}
