using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Authorization.Application.Assignments;

/// <param name="AclsDeleted">NodeAcl rows of Nodes that no longer exist.</param>
/// <param name="AssignmentsRemoved">Inert assignments.</param>
public sealed record ReconcileAclResult(int AclsDeleted, int AssignmentsRemoved)
{
    /// <summary>Rows whose <c>SpaceId</c> no longer matched the Node's Space and were corrected (issue 0144).</summary>
    public int AclsMoved { get; init; }
}

/// <summary>
/// The periodic reconciliation that repairs lost cleanup events (authorization.md 7.9, issue 0091): orphan NodeAcl rows and inert AdminAssignments.
/// Idempotent and run in batches. It never creates anything.
/// </summary>
public sealed class ReconcileAcl(
    INodeAclRepository acls,
    IAdminAssignmentRepository assignments,
    IIdentityQueries identity,
    IStorageQueries storage,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time)
{
    public int BatchSize { get; init; } = 500;

    public async Task<ReconcileAclResult> RunAsync(CancellationToken ct)
    {
        var (aclsDeleted, aclsMoved) = await ReconcileAclsAsync(ct);
        var removed = await ReconcileAssignmentsAsync(ct);
        return new ReconcileAclResult(aclsDeleted, removed) { AclsMoved = aclsMoved };
    }

    private async Task<(int Deleted, int Moved)> ReconcileAclsAsync(CancellationToken ct)
    {
        var deleted = 0;
        var moved = 0;
        Guid? after = null;
        while (true)
        {
            var page = await acls.ListNodeIdsPageAsync(after, BatchSize, ct);
            if (page.Count == 0)
                break;
            after = page[^1];
            var locations = await storage.GetNodeLocationsManyAsync(page, ct);
            var orphans = page.Where(id => !locations.ContainsKey(id)).ToList();
            var (pageDeleted, pageMoved) = await unitOfWork.ExecuteAsync(async token =>
                (await acls.DeleteByNodesAsync(orphans, token), await AclSpaces.CorrectAsync(acls, locations, token)), ct);
            deleted += pageDeleted;
            moved += pageMoved;
            if (page.Count < BatchSize)
                break;
        }

        if (deleted > 0 || moved > 0)
        {
            cache.Clear();
            var details = new Dictionary<string, string> { ["count"] = deleted.ToString(CultureInfo.InvariantCulture) };
            if (moved > 0)
                details["spaceCorrected"] = moved.ToString(CultureInfo.InvariantCulture);
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, AuthorizationAuditActions.AclReconciled,
                AuditOutcome.Succeeded, null, null, details, null), ct);
        }
        return (deleted, moved);
    }

    private async Task<int> ReconcileAssignmentsAsync(CancellationToken ct)
    {
        var removedTotal = 0;
        AssignmentRow? after = null;
        var users = new Dictionary<Guid, IdentityUserSummary?>();
        while (true)
        {
            var page = await assignments.ListPageAsync(after, BatchSize, ct);
            if (page.Count == 0)
                break;
            var removed = new List<AssignmentRow>();
            foreach (var row in page)
            {
                // The cached read only selects candidates; the decision is retaken with fresh reads inside the unit of work, right before
                // the delete, so a role that flipped back (admin -> user -> admin, reassigned) never loses a valid assignment.
                if (await IsInertAsync(row, users, ct) && await unitOfWork.ExecuteAsync(async token =>
                        await IsInertAsync(row, new Dictionary<Guid, IdentityUserSummary?>(), token)
                        && await assignments.RemoveAsync(row.AdminUserId, new AssignmentTarget(row.TargetType, row.TargetId), token), ct))
                    removed.Add(row);
            }
            after = page[^1];
            removedTotal += removed.Count;
            if (removed.Count > 0)
            {
                await AssignmentRemovals.NotifyAsync(audit, events, time, removed, AssignmentOrigins.Reconciled, ct);
            }
            if (page.Count < BatchSize)
                break;
        }
        if (removedTotal > 0)
            cache.Clear();
        return removedTotal;
    }

    private async Task<bool> IsInertAsync(AssignmentRow row, Dictionary<Guid, IdentityUserSummary?> users, CancellationToken ct)
    {
        if (await UserAsync(row.AdminUserId, users, ct) is not { Role: GlobalRole.Admin })
            return true;
        if (row.TargetType == AdminTargetType.User)
            return await UserAsync(row.TargetId, users, ct) is not { Role: GlobalRole.User };
        return await storage.GetSpaceSummaryAsync(row.TargetId, ct) is not { State: StorageSpaceState.Active };
    }

    private async Task<IdentityUserSummary?> UserAsync(Guid id, Dictionary<Guid, IdentityUserSummary?> known, CancellationToken ct)
    {
        if (!known.TryGetValue(id, out var user))
            known[id] = user = await identity.GetUserSummaryAsync(id, ct);
        return user;
    }
}
