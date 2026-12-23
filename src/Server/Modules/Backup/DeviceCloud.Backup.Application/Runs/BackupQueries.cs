using DeviceCloud.Backup.Application.Devices;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Releases;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0127: <see cref="IBackupQueries"/> over the repositories. Pure reads, no audit and no permission checks.</summary>
public sealed class BackupQueries(
    IBackupJobRepository jobs, IBackupRunRepository runs, IDeviceBackupStateStore states, IIdentityQueries identity, IBackupMaintenanceRuns maintenance,
    IAgentReleaseCatalog releases) : IBackupQueries
{
    private const int Page = 500;

    /// <summary>Issue 0150 (backup.md 3.2, 14.2): a fixed number of bulk reads, independent of how many jobs and runs there are.</summary>
    public async Task<BackupHealth> GetHealthAsync(bool includeRevoked, CancellationToken ct)
    {
        var catalog = await releases.GetAsync(ct);
        var devices = await ReadAllAsync(skip => includeRevoked
            ? identity.ListAllDevicesAsync(skip, Page, ct)
            : identity.ListActiveDevicesAsync(skip, Page, ct));
        var userNames = (await ReadAllAsync(skip => identity.ListUsersAsync(new IdentityUserFilter(Skip: skip, Take: Page), ct)))
            .ToDictionary(u => u.Id, u => u.UserName);

        var listed = devices.Select(d => d.Id).ToHashSet();
        var shown = (await jobs.ListAllAsync(ct)).Where(j => listed.Contains(j.DeviceId.Value)).ToList();
        var latest = (await runs.ListLatestByJobsAsync(shown.Select(j => j.Id).ToList(), ct)).ToDictionary(r => r.JobId);
        var jobsByDevice = shown.ToLookup(j => j.DeviceId.Value);
        var byDevice = (await states.ListAsync(ct)).ToDictionary(s => s.DeviceId.Value);

        var items = devices.Select(d =>
            {
                var state = byDevice.GetValueOrDefault(d.Id);
                var agent = state.Agent();
                var update = AgentUpdates.For(agent, catalog);
                return new BackupHealthDevice(
                d.Id, d.Name, d.Platform.ToString().ToLowerInvariant(), StatusName(d.Status), d.UserId, userNames.GetValueOrDefault(d.UserId, ""),
                state?.LastContactAt,
                jobsByDevice[d.Id].OrderBy(j => j.Name, StringComparer.Ordinal).ThenBy(j => j.Id.Value).Select(j => ToHealth(j, latest.GetValueOrDefault(j.Id))).ToList(),
                    agent, agent?.Version, state?.LastProtocolRejectedAt, update.Latest, update.Available);
            })
            // Devices with overdue jobs first (longest overdue first), then the longest without contact (never is the oldest).
            .Select(d => (Device: d, Overdue: d.Jobs.Min(j => j.OverdueSince)))
            .OrderBy(x => x.Overdue is null).ThenBy(x => x.Overdue)
            .ThenBy(x => x.Device.LastContactAt ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Device.DeviceName, StringComparer.Ordinal).ThenBy(x => x.Device.DeviceId)
            .Select(x => x.Device).ToList();

        return new BackupHealth(items, items.Sum(d => d.Jobs.Count(j => j.OverdueSince is not null)), await MaintenanceHealthAsync(ct),
            [.. catalog.Exclusions.Select(e => new BackupHealthAgentPackage(e.FileName, e.Reason))]);
    }

    private static BackupHealthJob ToHealth(BackupJob job, BackupRun? last) => new(
        job.Id.Value, job.Name, job.Enabled,
        last is null ? null : new BackupHealthRun(last.Id.Value, JobView.Snake(last.State), last.StartedAt, last.FinishedAt),
        job.LastSuccessfulRunAt, job.OverdueSince);

    private static string StatusName(IdentityDeviceStatus status) => status switch
    {
        IdentityDeviceStatus.Active => "active",
        IdentityDeviceStatus.RelinkRequired => "relink_required",
        _ => "revoked",
    };

    private async Task<IReadOnlyList<BackupHealthMaintenance>> MaintenanceHealthAsync(CancellationToken ct)
    {
        var latest = await maintenance.ListLatestAsync(null, 1, ct);
        return Enum.GetValues<BackupMaintenanceKind>().Select(kind =>
        {
            var last = latest.FirstOrDefault(r => r.Kind == kind);
            return new BackupHealthMaintenance(MaintenanceAdministration.NameOf(kind),
                last is null ? null : new BackupHealthLastRun(last.StartedAt, last.FinishedAt, last.Status.ToString()),
                last?.Status == MaintenanceStatus.Running);
        }).ToList();
    }

    private static async Task<List<T>> ReadAllAsync<T>(Func<int, Task<IReadOnlyList<T>>> read)
    {
        var all = new List<T>();
        while (true)
        {
            var page = await read(all.Count);
            all.AddRange(page);
            if (page.Count < Page) return all;
        }
    }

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
        var agent = state.Agent();
        var update = AgentUpdates.For(agent, await releases.GetAsync(ct));
        return new DeviceBackupSummary(deviceId, state?.LastContactAt, state?.LastProtocolVersion, items, agent, state?.LastProtocolRejectedAt, update.Latest, update.Available);
    }

    public async Task<IReadOnlyList<Guid>> ListActiveRunIdsAsync(Guid deviceId, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await foreach (var run in runs.ListActiveByDeviceAsync(new DeviceId(deviceId), ct)) ids.Add(run.Id.Value);
        return ids;
    }
}
