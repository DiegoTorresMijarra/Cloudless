using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>What a pass of <see cref="PurgeTrash.ExecuteExpiredAsync"/> did. <see cref="FailedRoots"/> are the roots whose purge broke off: the next pass resumes them.</summary>
public sealed record TrashPurgeResult(int RootsPurged, int NodesPurged, int VersionsPurged, long BytesFreed, int Batches, int FailedRoots, string? Interruption = null, IReadOnlyList<Exception>? Errors = null);

/// <summary>Answer of <c>POST /api/spaces/{id}/trash/empty</c>: the trash roots this call purged.</summary>
public sealed record EmptiedTrash(int PurgedRoots);

/// <summary>What the committed batches of one purge have deleted so far.</summary>
public sealed record PurgedSoFar(int Nodes, int Versions, long Bytes);

/// <summary>
/// Empty the trash, purge one trash root and purge the expired ones (issue 0062, storage.md 6.7). A trash root is purged in batches, each one a
/// transaction: the first takes the Space lock and the whole subtree <c>FOR UPDATE</c> and marks the root with <c>PurgeStartedAt</c> (so it can no
/// longer be restored); the later ones lock only the root and their own rows. Inside a batch the order is the one of 6.4: Nodes, Blobs in hash order,
/// counters. Only the Versions the batch really deleted release their Blob reference and their bytes (N5). Events go out after each commit.
/// </summary>
public sealed class PurgeTrash(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    private readonly VersionWriter _writer = new(nodes, spaces, versions, overrides, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    /// <summary>How many Nodes each transaction deletes.</summary>
    public int BatchSize { get; init; } = 500;

    /// <summary>How many batches in a row may delete nothing (another purge took their rows) before the purge gives up with <see cref="StorageBusyException"/>.</summary>
    public const int MaxEmptyBatchesInARow = 5;

    /// <summary>How many trash roots are read at a time.</summary>
    private const int RootsPageSize = 100;

    /// <summary>What one trash root has lost so far; it survives a failure, so the audit can say how far the purge got.</summary>
    private sealed class Progress
    {
        public int Nodes { get; set; }
        public int Versions { get; set; }
        public long Bytes { get; set; }
        public int Batches { get; set; }

        /// <summary>This call deleted the root itself.</summary>
        public bool RootDeleted { get; set; }

        public Action<PurgedSoFar>? BatchCommitted { get; init; }

        public void Add(Progress other)
        {
            Nodes += other.Nodes;
            Versions += other.Versions;
            Bytes += other.Bytes;
            Batches += other.Batches;
        }
    }

    // ---- DELETE /api/trash/{nodeId} ----

    /// <param name="batchCommitted">Told after each committed batch, so that a caller can say how far a purge that broke off got.</param>
    public Task PurgeNodeAsync(CurrentPrincipal principal, Guid nodeId, bool confirm, string? sourceAddress, CancellationToken ct,
        Action<PurgedSoFar>? batchCommitted = null) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await PurgeNodeCoreAsync(principal, new NodeId(nodeId), confirm, sourceAddress, batchCommitted, ct);
            return 0;
        });

    private async Task PurgeNodeCoreAsync(CurrentPrincipal principal, NodeId id, bool confirm, string? sourceAddress, Action<PurgedSoFar>? batchCommitted, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Delete, id.Value, sourceAddress, ct);
        if (!confirm)
            throw new NodeException(NodeErrorCodes.ConfirmationRequired, "Purging is irreversible: confirm it.");
        if (!node.IsTrashed)
            throw new StorageDomainException(StorageErrorCodes.NotInTrash);
        if (node.TrashRootId != node.Id)
            throw new StorageDomainException(StorageErrorCodes.NotATrashRoot, "Purge the Node that was sent to the trash, not what went with it.");

        var progress = new Progress { BatchCommitted = batchCommitted };
        try
        {
            await PurgeRootAsync(id, null, progress, ct);
        }
        catch (Exception e)
        {
            // Nothing was deleted and the purge was refused or lost the race (not in trash, storage busy): there is nothing to audit as an interruption.
            if (progress.Nodes == 0 && e is StorageDomainException { Code: StorageErrorCodes.NotInTrash } or StorageBusyException)
                throw;
            await RecordAsync(principal, StorageAuditActions.NodePurged, AuditOutcome.Failed, id.Value, sourceAddress, new Dictionary<string, string>
            {
                ["name"] = node.Name.Value,
                ["nodeCount"] = Text(progress.Nodes),
                ["versionsPurged"] = Text(progress.Versions),
                ["bytesFreed"] = Text(progress.Bytes),
                ["interruption"] = ct.IsCancellationRequested ? "cancelled" : "unexpected",
            });
            throw;
        }

        await RecordAsync(principal, StorageAuditActions.NodePurged, AuditOutcome.Succeeded, id.Value, sourceAddress, new Dictionary<string, string>
        {
            ["name"] = node.Name.Value,
            ["nodeCount"] = Text(progress.Nodes),
            ["versionsPurged"] = Text(progress.Versions),
            ["bytesFreed"] = Text(progress.Bytes),
        });
    }

    // ---- POST /api/spaces/{id}/trash/empty ----

    /// <summary>
    /// Purges every trash root of the Space. <c>PurgedRoots</c> counts the roots this call deleted itself: a root nested in another one goes with
    /// its ancestor and is not counted twice, and a root restored or purged by someone else in the meantime is skipped.
    /// </summary>
    public Task<EmptiedTrash> EmptyAsync(CurrentPrincipal principal, Guid spaceId, bool confirm, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(() => EmptyCoreAsync(principal, new SpaceId(spaceId), confirm, sourceAddress, ct));

    private async Task<EmptiedTrash> EmptyCoreAsync(CurrentPrincipal principal, SpaceId spaceId, bool confirm, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var space = await spaces.GetAsync(spaceId, ct) ?? throw new NodeException(SpaceErrorCodes.SpaceNotFound);
        await RequireAsync(principal, NodeActions.Admin, space.RootNodeId.Value, sourceAddress, ct);
        if (space.State == SpaceState.Deleting)
            throw new StorageDomainException(StorageErrorCodes.SpaceDeleting, "The Space is being deleted.");
        if (!confirm)
            throw new NodeException(NodeErrorCodes.ConfirmationRequired, "Emptying the trash is irreversible: confirm it.");

        var roots = new List<NodeId>();
        string? cursor = null;
        do
        {
            var page = await nodes.ListTrashAsync(spaceId, new TrashQuery(RootsPageSize, cursor), ct);
            roots.AddRange(page.Items.Select(e => e.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        var total = new Progress();
        var purgedRoots = 0;
        try
        {
            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                var progress = new Progress();
                try
                {
                    await PurgeRootAsync(root, spaceId, progress, ct);
                }
                catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NotInTrash)
                {
                    continue; // restored by someone else since the listing
                }
                finally
                {
                    total.Add(progress);
                }
                if (progress.RootDeleted)
                    purgedRoots++;
            }
        }
        catch (Exception)
        {
            await RecordAsync(principal, StorageAuditActions.TrashEmptied, AuditOutcome.Failed, space.RootNodeId.Value, sourceAddress,
                EmptiedDetails(purgedRoots, total, ct.IsCancellationRequested ? "cancelled" : "unexpected"));
            throw;
        }

        await RecordAsync(principal, StorageAuditActions.TrashEmptied, AuditOutcome.Succeeded, space.RootNodeId.Value, sourceAddress, EmptiedDetails(purgedRoots, total, null));
        return new EmptiedTrash(purgedRoots);
    }

    private static Dictionary<string, string> EmptiedDetails(int purgedRoots, Progress total, string? interruption)
    {
        var details = new Dictionary<string, string>
        {
            ["purgedRoots"] = Text(purgedRoots),
            ["nodeCount"] = Text(total.Nodes),
            ["versionsPurged"] = Text(total.Versions),
            ["bytesFreed"] = Text(total.Bytes),
        };
        if (interruption is not null)
            details["interruption"] = interruption;
        return details;
    }

    // ---- maintenance: trash-purge ----

    /// <summary>
    /// One pass of the daily job: the trash roots past <c>TrashedAt + TrashDays</c> and those whose purge had started (a crash left them half
    /// done), whatever their age. A root that breaks off does not stop the others; the next pass resumes it.
    /// </summary>
    public async Task<TrashPurgeResult> ExecuteExpiredAsync(CancellationToken ct)
    {
        var total = new Progress();
        var purgedRoots = 0;
        var failed = 0;
        var attempted = new HashSet<NodeId>();
        string? interruption = null;
        var errors = new List<Exception>();
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                // A root that failed stays in the list: ask for enough rows to get past the ones already tried.
                var page = await nodes.ListExpiredTrashRootsAsync(time.GetUtcNow(), RootsPageSize + attempted.Count, ct);
                var fresh = page.Where(id => !attempted.Contains(id)).Take(RootsPageSize).ToList();
                if (fresh.Count == 0)
                    break;
                foreach (var root in fresh)
                {
                    attempted.Add(root);
                    ct.ThrowIfCancellationRequested();
                    var progress = new Progress();
                    try
                    {
                        await PurgeRootAsync(root, null, progress, ct);
                    }
                    catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NotInTrash)
                    {
                        // restored since it was listed
                    }
                    catch (StorageDomainException e) when (e.Code == StorageErrorCodes.SpaceDeleting)
                    {
                        // its Space is being deleted: the deletion takes the trash with it
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        failed++;
                        errors.Add(e);
                    }
                    finally
                    {
                        total.Add(progress);
                    }
                    if (progress.RootDeleted)
                        purgedRoots++;
                }
            }
        }
        catch (Exception e)
        {
            // Cancelled or broken between roots: what was committed stays purged, so it is reported and not lost with the exception.
            interruption = ct.IsCancellationRequested ? "cancelled" : "unexpected";
            if (e is not OperationCanceledException)
                errors.Add(e);
        }

        if (total.Nodes > 0 || failed > 0 || interruption is not null)
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.TrashExpired,
                failed == 0 && interruption is null ? AuditOutcome.Succeeded : AuditOutcome.Failed, null, null, new Dictionary<string, string>
                {
                    ["purgedRoots"] = Text(purgedRoots),
                    ["nodeCount"] = Text(total.Nodes),
                    ["versionsPurged"] = Text(total.Versions),
                    ["bytesFreed"] = Text(total.Bytes),
                    ["batches"] = Text(total.Batches),
                    ["failedRoots"] = Text(failed),
                    ["interruption"] = interruption ?? "none",
                }, null), CancellationToken.None);

        return new TrashPurgeResult(purgedRoots, total.Nodes, total.Versions, total.Bytes, total.Batches, failed, interruption, errors.Count == 0 ? null : errors);
    }

    // ---- the purge of one trash root ----

    private sealed record BatchOutcome(PurgeResult Result, IReadOnlyList<QuotaThresholdReached> Warnings);

    /// <summary>Purges the subtree batch by batch until the root itself is gone (or was already gone, or is no longer in the Space <c>only</c>). Whatever was done stays in <paramref name="progress"/>, also on failure.</summary>
    private async Task PurgeRootAsync(NodeId root, SpaceId? only, Progress progress, CancellationToken ct)
    {
        var emptyInARow = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await unitOfWork.ExecuteAsync(token => PurgeBatchAsync(root, only, token), ct);
            if (outcome is null)
                return; // somebody else finished it, or it left the Space being emptied

            var result = outcome.Result;
            progress.Batches++;
            progress.Nodes += result.NodesDeleted;
            progress.Versions += result.Versions.Count;
            progress.Bytes += result.Versions.Sum(v => v.Size);
            progress.RootDeleted |= result.RootDeleted;
            progress.BatchCommitted?.Invoke(new PurgedSoFar(progress.Nodes, progress.Versions, progress.Bytes));
            // The batch is committed: its events go out whatever happens next.
            await PublishAsync(outcome, CancellationToken.None);

            if (result.RootGone)
                return;
            // The root is alive: a batch that deleted nothing lost the race against another purge of the same root. Ask again, with a limit so that
            // a root that nobody manages to empty does not spin forever.
            emptyInARow = result.NodesDeleted == 0 ? emptyInARow + 1 : 0;
            if (emptyInARow > MaxEmptyBatchesInARow)
                throw new StorageBusyException($"Purge of {root}: {emptyInARow} batches in a row deleted nothing and the root is still there.");
        }
    }

    private async Task<BatchOutcome?> PurgeBatchAsync(NodeId root, SpaceId? only, CancellationToken ct)
    {
        var current = await nodes.GetAsync(root, ct);
        if (current is null || (only is { } space && current.SpaceId != space))
            return null;

        PurgeResult? result;
        if (current.PurgeStartedAt is null)
        {
            // The first batch (the root has no PurgeStartedAt yet) takes the Space lock before the subtree, as every other writer of the tree does.
            // Holding the lock of the current Space keeps the root in it; the repository locks the rows.
            result = await TreeLockRevalidation.ExecuteAsync(nodes, unitOfWork, settings.Current.TreeLockRevalidationAttempts, [root],
                _ => Task.CompletedTask,
                async token =>
                {
                    var locked = await nodes.GetAsync(root, token);
                    if (locked is null || (only is { } emptied && locked.SpaceId != emptied))
                        return (PurgeResult?)null;
                    return await nodes.PurgeTrashedSubtreeAsync(root, BatchSize, token);
                }, ct);
        }
        else
        {
            result = await nodes.PurgeTrashedSubtreeAsync(root, BatchSize, ct);
        }
        if (result is null)
            return null;

        if (result.Versions.Count == 0)
            return new BatchOutcome(result, []);

        // Level 4 of 6.4: the Blobs in hash order, once for the batch, after the Nodes that the repository locked.
        await blobs.LockManyAsync(result.Versions.Select(v => v.BlobHash).Distinct().ToList(), ct);
        // N5 of 6.14: the repository returned only the rows this batch deleted, so only they release a reference and bytes.
        foreach (var version in result.Versions)
            await blobs.RemoveReferenceAsync(version.BlobHash, ct);

        // Level 5: the Space counter first, then the users in Id order.
        var users = result.Versions.GroupBy(v => v.UploadedByUserId).OrderBy(g => g.Key.Value)
            .Select(g => new UserUsageDelta(g.Key, -g.Sum(v => v.Size))).ToList();
        var warnings = await _writer.ApplyUsageAsync(result.Space, new UsagePlan(-result.Versions.Sum(v => v.Size), users), 0, ct);
        return new BatchOutcome(result, warnings);
    }

    private async Task PublishAsync(BatchOutcome outcome, CancellationToken ct)
    {
        var space = outcome.Result.Space.Value;
        foreach (var v in outcome.Result.Versions)
            await TryPublishAsync(new FileVersionPurged(v.Id.Value, v.NodeId.Value, space, v.BlobHash.Value, FilePurgeReason.Trash,
                v.AncestorIds ?? [], v.NodeName, v.WasCurrent), ct);
        if (outcome.Result.DeletedNodes.Count > 0)
            await TryPublishAsync(new NodePurged(space, outcome.Result.DeletedNodes.Select(n => n.Value).ToList()), ct);
        foreach (var warning in outcome.Warnings)
            await TryPublishAsync(warning, ct);
    }

    private async Task TryPublishAsync(IStorageEvent @event, CancellationToken ct)
    {
        try
        {
            await events.PublishAsync(@event, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Best effort, like the rest of the events published after a commit.
        }
    }

    private async Task RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
    }

    private Task RecordAsync(CurrentPrincipal principal, string action, AuditOutcome outcome, Guid nodeId, string? sourceAddress, Dictionary<string, string> details) =>
        audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), action, outcome, nodeId, null, details, sourceAddress), CancellationToken.None);

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
