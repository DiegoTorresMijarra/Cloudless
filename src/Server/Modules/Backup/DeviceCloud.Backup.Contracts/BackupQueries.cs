namespace DeviceCloud.Backup.Contracts;

/// <summary>The last Run of a Job, as seen by other modules.</summary>
public sealed record DeviceBackupRunSummary(Guid RunId, string State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A Job of a Device with its last Run; <c>OverdueSince</c> is the mark of backup.md section 6.</summary>
public sealed record DeviceBackupJobSummary(Guid JobId, string Name, DeviceBackupRunSummary? LastRun, DateTimeOffset? OverdueSince);

/// <summary>The program a Device last reported in the <c>DeviceCloud-Agent</c> header (backup.md 15.2).</summary>
public sealed record DeviceBackupAgent(string Product, string Version, string Os, string Arch, DateTimeOffset ReportedAt);

/// <summary>Operational state of the backups of a Device: last contact, protocol version and Jobs.</summary>
public sealed record DeviceBackupSummary(Guid DeviceId, DateTimeOffset? LastContactAt, int? ProtocolVersion, IReadOnlyList<DeviceBackupJobSummary> Jobs,
    DeviceBackupAgent? Agent = null, DateTimeOffset? ProtocolRejectedAt = null,
    string? LatestAgentVersion = null, bool UpdateAvailable = false);

/// <summary>The last Run of a Job in the health panel.</summary>
public sealed record BackupHealthRun(Guid RunId, string State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A Job in the health panel. It carries no path of any kind.</summary>
public sealed record BackupHealthJob(Guid JobId, string Name, bool Enabled, BackupHealthRun? LastRun, DateTimeOffset? LastSuccessfulRunAt, DateTimeOffset? OverdueSince);

public sealed record BackupHealthDevice(
    Guid DeviceId, string DeviceName, string Platform, string Status, Guid UserId, string UserName, DateTimeOffset? LastContactAt, IReadOnlyList<BackupHealthJob> Jobs,
    DeviceBackupAgent? Agent = null, string? AgentVersion = null, DateTimeOffset? ProtocolRejectedAt = null,
    string? LatestAgentVersion = null, bool UpdateAvailable = false);

public sealed record BackupHealthLastRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Status);

public sealed record BackupHealthMaintenance(string Kind, BackupHealthLastRun? LastRun, bool Running);

/// <summary>An agent package the server does not offer (backup.md 15.3): <c>missing</c>, <c>mismatch</c> or <c>invalid</c>.</summary>
public sealed record BackupHealthAgentPackage(string FileName, string Reason);

/// <summary>Panel of backup.md section 14.2.</summary>
public sealed record BackupHealth(IReadOnlyList<BackupHealthDevice> Devices, int OverdueJobs, IReadOnlyList<BackupHealthMaintenance> Maintenance,
    IReadOnlyList<BackupHealthAgentPackage>? AgentPackageWarnings = null);

/// <summary>Public facade of Backup for other modules (backup.md 3.2). It does no permission checks: the caller authorizes.</summary>
public interface IBackupQueries
{
    Task<DeviceBackupSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct);

    Task<IReadOnlyList<Guid>> ListActiveRunIdsAsync(Guid deviceId, CancellationToken ct);

    /// <summary>Every Device of every user (the revoked ones only if <paramref name="includeRevoked"/>) with its Jobs, and the maintenance jobs of Backup.</summary>
    Task<BackupHealth> GetHealthAsync(bool includeRevoked, CancellationToken ct);
}
