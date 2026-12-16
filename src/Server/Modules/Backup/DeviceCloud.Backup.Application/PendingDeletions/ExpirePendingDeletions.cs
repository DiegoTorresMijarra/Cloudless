using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.PendingDeletions;

/// <summary>Maintenance pass of backup.md 6.10: the Pending decisions past their expiry become Expired; the Nodes are kept.</summary>
public sealed class ExpirePendingDeletions(JobSupport support, IPendingDeletionRepository pendings, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork)
{
    public async Task<int> ExecuteAsync(CancellationToken ct)
    {
        var expired = new List<PendingDeletion>();
        await foreach (var value in pendings.ListExpiredAsync(support.Now, ct)) expired.Add(value);

        var count = 0;
        foreach (var candidate in expired)
        {
            var done = await unitOfWork.ExecuteAsync(async token =>
            {
                var locked = await pendings.LockAsync(candidate.Id, token);
                if (locked is null || locked.State != PendingDeletionState.Pending || locked.ExpiresAt > support.Now) return false;
                locked.State = PendingDeletionState.Expired;
                locked.DecidedAt = support.Now;
                await pendings.UpdateAsync(locked, token);
                return true;
            }, ct);
            if (!done) continue;
            count++;
            var run = await runs.GetAsync(candidate.RunId, ct);
            await support.RunAuditAsync(AuditPrincipal.System, BackupAuditActions.DeletionExpired, run?.DeviceRootNodeId.Value ?? Guid.Empty, candidate.RunId.Value,
                new Dictionary<string, string> { ["pendingDeletionId"] = candidate.Id.ToString(), ["fileCount"] = candidate.FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                null, ct);
        }
        return count;
    }
}
