using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

public enum MaintenanceOutcome { Skipped, Succeeded, Failed }

internal static class SkeletonExtensions { public static T Touch<T>(this T value, params object[] used) => value; }

/// <summary>Issue 0122 (backup.md 6.12): placeholder, filled in by the implementation.</summary>
public sealed class BackupMaintenance(IBackupMaintenanceLock gate, IBackupMaintenanceRuns records, TimeProvider clock)
{
    public Task<MaintenanceOutcome> RunAsync(BackupMaintenanceKind kind, Func<CancellationToken, Task<IReadOnlyDictionary<string, int>>> work, CancellationToken ct) =>
        Task.FromResult(MaintenanceOutcome.Skipped.Touch(gate, records, clock, work));
}
