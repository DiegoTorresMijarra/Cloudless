using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0127: <see cref="IBackupQueries"/> over the repositories. Pure reads, no audit and no permission checks.</summary>
#pragma warning disable CS9113 // skeleton
public sealed class BackupQueries(
    IBackupJobRepository jobs, IBackupRunRepository runs, IDeviceBackupStateStore states, IIdentityQueries identity, IBackupMaintenanceRuns maintenance) : IBackupQueries
{
    public Task<BackupHealth> GetHealthAsync(bool includeRevoked, CancellationToken ct) => Task.FromResult(new BackupHealth([], 0, []));

    public async Task<DeviceBackupSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct)
    {
        var device = new DeviceId(deviceId);
        var state = await states.GetAsync(device, ct);
        var list = await jobs.ListByDeviceAsync(device, false, ct);
        if (state is null && list.Count == 0) return null;
        var items = new List<DeviceBackupJobSummary>(list.Count);
        foreach (var job in list.OrderBy(j => j.Name, StringComparer.Ordinal))
        {
            var last = (await runs.ListByJobAsync(job.Id, new RunQuery(Limit: 1), ct)).Items.FirstOrDefault();
            items.Add(new DeviceBackupJobSummary(job.Id.Value, job.Name,
                last is null ? null : new DeviceBackupRunSummary(last.Id.Value, JobView.Snake(last.State), last.StartedAt, last.FinishedAt), job.OverdueSince));
        }
        return new DeviceBackupSummary(deviceId, state?.LastContactAt, state?.LastProtocolVersion, items);
    }

    public async Task<IReadOnlyList<Guid>> ListActiveRunIdsAsync(Guid deviceId, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await foreach (var run in runs.ListActiveByDeviceAsync(new DeviceId(deviceId), ct)) ids.Add(run.Id.Value);
        return ids;
    }
}
