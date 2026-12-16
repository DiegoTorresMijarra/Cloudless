using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.PendingDeletions;

/// <summary>
/// Issue 0121: the owner confirms a retained mass deletion (backup.md 6.6). The decision is claimed first (Pending to Confirmed) in one
/// transaction; then, outside it, each Node goes to the trash with the owner's rights. A Node that is no longer under its source, or that a
/// later Run saw again, is skipped. A crash between the claim and the end leaves Nodes in place, the safe direction.
/// </summary>
public sealed class ConfirmPendingDeletion(JobSupport support, IPendingDeletionRepository pendings, IBackupRunRepository runs, IRunPlanRepository plan,
    IStorageIngestion ingestion, IBackupUnitOfWork unitOfWork)
{
    private const int PageSize = 1000;
    private const int BusyTries = 3;

    public async Task<JobOutcome<ConfirmResult>> ExecuteAsync(CurrentPrincipal principal, Guid id, bool confirm, string? sourceAddress, CancellationToken ct)
    {
        var (found, code) = await PendingDeletionAccess.FindAsync(support, pendings, principal, id, "pending-deletions.confirm", sourceAddress, ct);
        if (found is null) return JobOutcome.Fail<ConfirmResult>(code!);

        var claimed = await unitOfWork.ExecuteAsync<string?>(async token =>
        {
            var locked = await pendings.LockAsync(found.Id, token);
            if (locked is null || locked.State != PendingDeletionState.Pending) return JobErrorCodes.PendingDeletionNotPending;
            if (!confirm) return JobErrorCodes.ConfirmationRequired;
            locked.State = PendingDeletionState.Confirmed;
            locked.DecidedAt = support.Now;
            locked.DecidedByUserId = new UserId(principal.UserId);
            await pendings.UpdateAsync(locked, token);
            return null;
        }, ct);
        if (claimed is not null) return JobOutcome.Fail<ConfirmResult>(claimed);

        var run = await runs.GetAsync(found.RunId, ct);
        var items = new List<PendingDeletionItem>();
        for (var offset = 0; ; offset += PageSize)
        {
            var page = await pendings.ListItemsAsync(found.Id, offset, PageSize, ct);
            items.AddRange(page);
            if (page.Count < PageSize) break;
        }

        var seen = run is null
            ? new HashSet<NodeId>()
            : await plan.FindSeenByLaterRunsAsync(found.JobId, found.CreatedAt, found.RunId, [.. items.Select(i => i.NodeId)], ct);

        var changed = new List<PendingDeletionItem>();
        foreach (var group in items.Where(i => i.Outcome is null).GroupBy(i => i.SourceName))
        {
            var folder = run is null ? null : await EnsureFolderAsync(principal, run, group.Key, ct);
            if (folder is not FolderResult.Ok ok)
            {
                var outcome = folder is FolderResult.Denied ? DeletionOutcomes.Denied : DeletionOutcomes.NotFound;
                foreach (var item in group) { item.Outcome = outcome; changed.Add(item); }
                continue;
            }
            foreach (var item in group)
            {
                item.Outcome = seen.Contains(item.NodeId) ? DeletionOutcomes.SeenByLaterRun : await TrashAsync(principal, item, ok.FolderNodeId, ct);
                changed.Add(item);
            }
        }
        if (changed.Count > 0) await pendings.UpdateItemsAsync(changed, ct);

        var trashed = items.Count(i => i.Outcome == DeletionOutcomes.Trashed);
        var skipped = items.Where(i => i.Outcome is DeletionOutcomes.OutsideSource or DeletionOutcomes.SeenByLaterRun or DeletionOutcomes.Denied
                                       or DeletionOutcomes.NotAFile or DeletionOutcomes.Busy)
            .Select(i => new SkippedDeletion(i.NodeId.Value, i.Outcome!)).ToList();

        await support.RunAuditAsync(JobSupport.ActorOf(principal), BackupAuditActions.DeletionConfirmed, run?.DeviceRootNodeId.Value ?? Guid.Empty, found.RunId.Value,
            new Dictionary<string, string>
            {
                ["pendingDeletionId"] = id.ToString(),
                ["trashed"] = trashed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["skipped"] = skipped.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, sourceAddress, ct);
        return JobOutcome.Ok(new ConfirmResult(trashed, skipped));
    }

    private async Task<FolderResult> EnsureFolderAsync(CurrentPrincipal principal, BackupRun run, string source, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, source, ct);
            if (folder is not FolderResult.Busy || attempt >= BusyTries) return folder;
        }
    }

    private async Task<string> TrashAsync(CurrentPrincipal principal, PendingDeletionItem item, Guid sourceNode, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await ingestion.TrashFileUnderAsync(principal, item.NodeId.Value, sourceNode, ct);
            switch (result)
            {
                case TrashFileResult.Trashed: return DeletionOutcomes.Trashed;
                case TrashFileResult.NotFound or TrashFileResult.AlreadyInTrash: return DeletionOutcomes.NotFound;
                case TrashFileResult.NotAFile: return DeletionOutcomes.NotAFile;
                case TrashFileResult.OutsideAncestor: return DeletionOutcomes.OutsideSource;
                case TrashFileResult.Denied: return DeletionOutcomes.Denied;
                default:
                    if (attempt >= BusyTries) return DeletionOutcomes.Busy;
                    break;
            }
        }
    }
}
