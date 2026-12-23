using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Health;

/// <summary>Issue 0150 (backup.md 14.2): the Backup panel. Only a superadmin reads it (the endpoint demands the interactive session); a refusal is audited.</summary>
public sealed class GetBackupHealth(IBackupQueries queries, IAuditLog audit, TimeProvider clock)
{
    public const string Operation = "health.get";

    public async Task<JobOutcome<BackupHealth>> ExecuteAsync(CurrentPrincipal principal, bool includeRevoked, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Role != GlobalRole.Superadmin)
        {
            await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), AuditPrincipal.User(principal.UserId), BackupAuditActions.AccessDenied, AuditOutcome.Denied,
                null, null, new Dictionary<string, string> { ["reason"] = MaintenanceAdministration.SuperadminRequired, ["operation"] = Operation }, sourceAddress), ct);
            return JobOutcome.Fail<BackupHealth>(MaintenanceAdministration.SuperadminRequired);
        }
        return JobOutcome.Ok(await queries.GetHealthAsync(includeRevoked, ct));
    }
}
