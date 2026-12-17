namespace DeviceCloud.Backup.Contracts;

/// <summary>The last Run of a Job, as seen by other modules.</summary>
public sealed record DeviceBackupRunSummary(Guid RunId, string State, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A Job of a Device with its last Run; <c>OverdueSince</c> is the mark of backup.md section 6.</summary>
public sealed record DeviceBackupJobSummary(Guid JobId, string Name, DeviceBackupRunSummary? LastRun, DateTimeOffset? OverdueSince);

/// <summary>Operational state of the backups of a Device: last contact, protocol version and Jobs.</summary>
public sealed record DeviceBackupSummary(Guid DeviceId, DateTimeOffset? LastContactAt, int? ProtocolVersion, IReadOnlyList<DeviceBackupJobSummary> Jobs);

/// <summary>Public facade of Backup for other modules (backup.md 3.2). It does no permission checks: the caller authorizes.</summary>
public interface IBackupQueries
{
    Task<DeviceBackupSummary?> GetDeviceSummaryAsync(Guid deviceId, CancellationToken ct);

    Task<IReadOnlyList<Guid>> ListActiveRunIdsAsync(Guid deviceId, CancellationToken ct);
}
