using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Devices;

public sealed record DeviceSettingsView(long? UploadBandwidthLimitBytesPerSecond, int Version);

/// <summary>Issue 0179: the settings of a Device, for its owner, a superadmin or an admin who manages the owner.</summary>
public sealed class GetDeviceSettings(JobSupport support, IDeviceBackupSettingsStore settings, IAdministrationScope scope)
{
    public Task<JobOutcome<DeviceSettingsView>> ExecuteAsync(CurrentPrincipal principal, Guid deviceId, string? sourceAddress, CancellationToken ct)
    {
        _ = (support, settings, scope);
        return Task.FromResult(JobOutcome.Fail<DeviceSettingsView>("not_implemented"));
    }
}

/// <summary>Issue 0179: only the owner changes the settings of their Device.</summary>
public sealed class UpdateDeviceSettings(JobSupport support, IDeviceBackupSettingsStore settings, IAdministrationScope scope)
{
    public Task<JobOutcome<DeviceSettingsView>> ExecuteAsync(CurrentPrincipal principal, Guid deviceId, long? uploadBandwidthLimitBytesPerSecond,
        int? ifMatch, string? sourceAddress, CancellationToken ct)
    {
        _ = (support, settings, scope);
        return Task.FromResult(JobOutcome.Fail<DeviceSettingsView>("not_implemented"));
    }
}
