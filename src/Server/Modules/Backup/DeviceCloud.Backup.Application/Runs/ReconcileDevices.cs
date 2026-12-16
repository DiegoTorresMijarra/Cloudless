using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What a <see cref="ReconcileDevices"/> pass did.</summary>
public sealed record ReconcileDevicesResult(int Devices, int Cut, int Errors);

/// <summary>Issue 0122 (backup.md 6.11 and 6.12): placeholder, filled in by the implementation.</summary>
public sealed class ReconcileDevices(IBackupRunRepository runs, IIdentityQueries identity, RunTerminator terminator)
{
    public Task<ReconcileDevicesResult> ExecuteAsync(CancellationToken ct) { _ = (runs, identity, terminator); return Task.FromResult(new ReconcileDevicesResult(0, 0, 0)); }
}
