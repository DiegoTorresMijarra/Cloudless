using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.PendingDeletions;

/// <summary>Issue 0121: the owner lists the PendingDeletions of a Job and reads the items of one by page (backup.md 6.6).</summary>
public sealed class QueryPendingDeletions(JobSupport support, IBackupJobRepository jobs, IPendingDeletionRepository pendings)
{
    private const int MaxLimit = 500;

    public async Task<JobOutcome<IReadOnlyList<PendingDeletionSummary>>> ListAsync(CurrentPrincipal principal, Guid jobId, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.User || principal.SessionKind != SessionKind.Pwa) return JobOutcome.Fail<IReadOnlyList<PendingDeletionSummary>>(JobErrorCodes.InteractiveSessionRequired);
        var (job, code) = await support.FindOwnJobAsync(principal, jobs, jobId, "pending-deletions.list", sourceAddress, ct);
        if (job is null) return JobOutcome.Fail<IReadOnlyList<PendingDeletionSummary>>(code!);
        var list = await pendings.ListByJobAsync(job.Id, ct);
        return JobOutcome.Ok<IReadOnlyList<PendingDeletionSummary>>([.. list.Select(PendingDeletionAccess.Summary)]);
    }

    public async Task<JobOutcome<PendingDeletionDetail>> GetAsync(CurrentPrincipal principal, Guid id, int offset, int limit, string? sourceAddress, CancellationToken ct)
    {
        var (value, code) = await PendingDeletionAccess.FindAsync(support, pendings, principal, id, "pending-deletions.get", sourceAddress, ct);
        if (value is null) return JobOutcome.Fail<PendingDeletionDetail>(code!);
        var items = await pendings.ListItemsAsync(value.Id, Math.Max(0, offset), Math.Clamp(limit, 1, MaxLimit), ct);
        return JobOutcome.Ok(new PendingDeletionDetail(PendingDeletionAccess.Summary(value), [.. items.Select(i => new PendingDeletionItemView(i.NodeId.Value, i.SourceName, i.RelativePath))]));
    }
}
