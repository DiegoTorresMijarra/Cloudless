using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>The backup of the Devices of a principal (backup.md 17.1). It never carries client paths.</summary>
public sealed record BackupOverview(IReadOnlyList<OverviewDevice> Devices);

public sealed record OverviewDevice(Guid DeviceId, string Name, string Platform, string Status, DateTimeOffset? LastContactAt, IReadOnlyList<OverviewJob> Jobs);

public sealed record OverviewJob(Guid JobId, string Name, bool Enabled, ScheduleInput Schedule, IReadOnlyList<OverviewSource> Sources, Guid TargetNodeId,
    OverviewRun? LastRun, DateTimeOffset? OverdueSince, int DeletionPending);

public sealed record OverviewSource(string Name);

public sealed record OverviewRun(Guid RunId, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, RunStatsView Stats);

/// <summary>Issue 0280: what an AI credential (and the owner in the PWA) can know about the backups of the owner.</summary>
public sealed class GetBackupOverview(JobSupport support, IAuthorizationQueries authorization, IIdentityQueries identity, IBackupJobRepository jobs, IBackupRunRepository runs,
    IPendingDeletionRepository pendings, IDeviceBackupStateStore states)
{
    private const int PageSize = 500;

    /// <summary>
    /// The Devices of the principal, active or waiting to be linked again, with their Jobs whose DeviceRoot the principal can read. A
    /// <paramref name="deviceId"/> that is not one of them is <c>device_not_found</c>. One query per kind of data, whatever the number of Jobs.
    /// </summary>
    public async Task<JobOutcome<BackupOverview>> GetAsync(CurrentPrincipal principal, Guid? deviceId, string? sourceAddress, CancellationToken ct)
    {
        var pwa = principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa };
        if (!pwa && !AiAccess.IsAi(principal)) return JobOutcome.Fail<BackupOverview>(JobErrorCodes.InteractiveSessionRequired);

        var devices = await OwnDevicesAsync(principal.UserId, ct);
        if (deviceId is { } id)
        {
            devices = devices.Where(d => d.Id == id).ToList();
            if (devices.Count == 0)
            {
                // Audits the Device of another user; a revoked or unknown one is only not found.
                await support.LoadOwnDeviceAsync(principal, id, false, "backup.overview", sourceAddress, ct);
                return JobOutcome.Fail<BackupOverview>(JobErrorCodes.DeviceNotFound);
            }
        }

        var shown = devices.Select(d => d.Id).ToHashSet();
        var owned = (await jobs.ListByOwnerAsync(new UserId(principal.UserId), ct)).Where(j => shown.Contains(j.DeviceId.Value)).ToList();
        var readable = await AiAccess.ReadableRootsAsync(authorization, principal, owned.Select(j => j.DeviceRootNodeId.Value), ct);
        owned = owned.Where(j => readable.Contains(j.DeviceRootNodeId.Value)).ToList();

        var ids = owned.Select(j => j.Id).ToList();
        var latest = (await runs.ListLatestByJobsAsync(ids, ct)).ToDictionary(r => r.JobId);
        var pending = (await pendings.ListPendingByJobsAsync(ids, ct)).ToDictionary(p => p.JobId, p => p.FileCount);
        var contacts = (await states.ListAsync(ct)).Where(s => shown.Contains(s.DeviceId.Value)).ToDictionary(s => s.DeviceId.Value, s => s.LastContactAt);
        var byDevice = owned.ToLookup(j => j.DeviceId.Value);

        return JobOutcome.Ok(new BackupOverview([.. devices.Select(d => new OverviewDevice(
            d.Id, d.Name, d.Platform.ToString().ToLowerInvariant(), d.Status == IdentityDeviceStatus.Active ? "active" : "relink_required",
            contacts.GetValueOrDefault(d.Id),
            [.. byDevice[d.Id].Select(j => Job(j, latest.GetValueOrDefault(j.Id), pending.GetValueOrDefault(j.Id)))]))]));
    }

    private async Task<List<IdentityDeviceSummary>> OwnDevicesAsync(Guid userId, CancellationToken ct)
    {
        var own = new List<IdentityDeviceSummary>();
        for (var skip = 0; ; skip += PageSize)
        {
            var page = await identity.ListActiveDevicesAsync(skip, PageSize, ct);
            own.AddRange(page.Where(d => d.UserId == userId));
            if (page.Count < PageSize) return own;
        }
    }

    private static OverviewJob Job(BackupJob job, BackupRun? last, int deletionPending) => new(job.Id.Value, job.Name, job.Enabled,
        new ScheduleInput(JobView.Snake(job.Schedule.Kind), job.Schedule.IntervalMinutes, job.Schedule.CronExpression, job.Schedule.TimeZoneId,
            job.Schedule.WifiOnly, job.Schedule.ChargingOnly),
        [.. job.Sources.Select(s => new OverviewSource(s.Name))], job.TargetFolderNodeId.Value,
        last is null ? null : new OverviewRun(last.Id.Value, JobView.Snake(last.State), last.StartedAt, last.FinishedAt, RunReports.StatsOf(last)),
        job.OverdueSince, deletionPending);
}
