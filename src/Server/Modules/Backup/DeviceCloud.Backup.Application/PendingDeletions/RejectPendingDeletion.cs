using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.PendingDeletions;

/// <summary>Issue 0121: the owner discards a retained mass deletion; the Nodes are kept (backup.md 6.6).</summary>
public sealed class RejectPendingDeletion(JobSupport support, IPendingDeletionRepository pendings, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork)
{
    public async Task<JobOutcome<bool>> ExecuteAsync(CurrentPrincipal principal, Guid id, string? sourceAddress, CancellationToken ct)
    {
        var (found, code) = await PendingDeletionAccess.FindAsync(support, pendings, principal, id, "pending-deletions.reject", sourceAddress, ct);
        if (found is null) return JobOutcome.Fail<bool>(code!);

        var done = await unitOfWork.ExecuteAsync(async token =>
        {
            var locked = await pendings.LockAsync(found.Id, token);
            if (locked is null || locked.State != PendingDeletionState.Pending) return false;
            locked.State = PendingDeletionState.Rejected;
            locked.DecidedAt = support.Now;
            locked.DecidedByUserId = new UserId(principal.UserId);
            await pendings.UpdateAsync(locked, token);
            return true;
        }, ct);
        if (!done) return JobOutcome.Fail<bool>(JobErrorCodes.PendingDeletionNotPending);

        var run = await runs.GetAsync(found.RunId, ct);
        await support.RunAuditAsync(JobSupport.ActorOf(principal), BackupAuditActions.DeletionRejected, run?.DeviceRootNodeId.Value ?? Guid.Empty, found.RunId.Value,
            new Dictionary<string, string> { ["pendingDeletionId"] = id.ToString(), ["fileCount"] = found.FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            sourceAddress, ct);
        return JobOutcome.Ok(true);
    }
}
