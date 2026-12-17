using DeviceCloud.Backup.Domain;

namespace DeviceCloud.Backup.Application.Jobs;

/// <summary>Issue 0125 (backup.md 6.12): one scheduled pass of <see cref="DetectOverdueJobs"/> under the maintenance lock and its record.</summary>
public sealed class DetectOverdueJobsPass(BackupMaintenance maintenance, DetectOverdueJobs detect) : IMaintenancePass
{
    public BackupMaintenanceKind Kind => BackupMaintenanceKind.DetectOverdue;

    public Task<MaintenanceOutcome> RunAsync(CancellationToken ct, Action<Guid>? begun = null) =>
        maintenance.RunAsync(Kind, async token =>
        {
            var result = await detect.ExecuteAsync(token);
            return new Dictionary<string, int> { ["examined"] = result.Examined, ["marked"] = result.Marked, ["errors"] = result.Errors };
        }, ct, begun);
}
