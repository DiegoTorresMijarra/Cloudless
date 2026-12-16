using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Issue 0122 (backup.md 6.12): one scheduled pass of <see cref="ReconcileDevices"/> under the maintenance lock and its record.</summary>
public sealed class ReconcileDevicesPass(BackupMaintenance maintenance, ReconcileDevices reconcile)
{
    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct) =>
        maintenance.RunAsync(BackupMaintenanceKind.ReconcileDevices, async token =>
        {
            var result = await reconcile.ExecuteAsync(token);
            return new Dictionary<string, int> { ["devices"] = result.Devices, ["cut"] = result.Cut, ["errors"] = result.Errors };
        }, ct);
}
