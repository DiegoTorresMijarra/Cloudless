using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Health;

/// <summary>Issue 0150 (backup.md 14.2).</summary>
#pragma warning disable CS9113 // skeleton
public sealed class GetBackupHealth(IBackupQueries queries, IAuditLog audit, TimeProvider clock)
{
    public const string Operation = "health.get";

    public Task<JobOutcome<BackupHealth>> ExecuteAsync(CurrentPrincipal principal, bool includeRevoked, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Ok(new BackupHealth([], 0, [])));
}
