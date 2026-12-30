using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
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
    public Task<JobOutcome<BackupOverview>> GetAsync(CurrentPrincipal principal, Guid? deviceId, string? sourceAddress, CancellationToken ct)
    {
        _ = (support, authorization, identity, jobs, runs, pendings, states);
        return Task.FromResult(JobOutcome.Ok(new BackupOverview([])));
    }
}
