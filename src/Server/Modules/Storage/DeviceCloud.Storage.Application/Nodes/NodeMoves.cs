using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Body of <c>PATCH /api/nodes/{id}</c>: a new name, a new parent, or both. <see cref="Confirm"/> accepts a stricter versioning policy at the destination.</summary>
public sealed record UpdateNodeCommand(string? Name, Guid? ParentId, bool Confirm = false);

/// <summary>A move decided without doing it: what would change, and how many Versions a stricter policy of the destination would purge.</summary>
public sealed record MovePreview(Node Node, NodeId ParentId, string Name, int AffectedVersions);

/// <summary>
/// Rename and move a Node, also to another Space (issues 0053 and 0143, storage.md 2.2, 5.2, 6.4, 12.1). Only the Node rows, <c>NodeClosure</c>
/// and the usage of the Spaces change: Versions and Blobs are never touched. Authorization: <c>move</c> on the Node, <c>delete</c> too if it
/// changes Space, and <c>write</c> on the destination when the parent changes. The transaction
/// takes the Space lock, then the subtree (FOR NO KEY UPDATE, in Id order), then the destination (FOR SHARE, re-checking it is active), and
/// computes the destination's ancestors after the locks, so a crossed pair of moves ends in <c>invalid_move</c> for the second one.
/// </summary>
public sealed class NodeMoves(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IUsageCounterStore counters,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    /// <summary>How many times the request is decided again when, under the lock, the Node is not where it was read (another request moved it).</summary>
    private const int MaxAttempts = 3;

    private sealed record Outcome(NodeId Node, NodeId OldParent, NodeId NewParent, string OldName, string NewName)
    {
        public bool Moved => OldParent != NewParent;
        public bool Renamed => OldName != NewName;
        public required SpaceId OldSpace { get; init; }
        public required SpaceId NewSpace { get; init; }
        public bool CrossedSpaces => OldSpace != NewSpace;
        public SubtreeTransfer? Transfer { get; init; }
        public IReadOnlyList<QuotaThresholdReached> Warnings { get; init; } = [];
    }

    public Task UpdateAsync(CurrentPrincipal principal, Guid nodeId, UpdateNodeCommand command, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await UpdateCoreAsync(principal, new NodeId(nodeId), command, byAi: false, null, sourceAddress, ct);
            return 0;
        });

    /// <summary>
    /// <see cref="UpdateAsync"/> for <c>storage.move_node</c>, whose requester is always an AI, also when a person approves it: it neither leaves
    /// the Space nor touches the copy of a Device (Q159). Decided again under the locks.
    /// </summary>
    public Task MoveWithinSpaceAsync(CurrentPrincipal principal, Guid nodeId, UpdateNodeCommand command, string? sourceAddress, CancellationToken ct) =>
        MoveWithinSpaceAsync(principal, nodeId, command, null, sourceAddress, ct);

    /// <param name="checkPurged">
    /// Gets, under the locks, how many Versions the move would purge, and throws to leave the Node where it is.
    /// </param>
    internal Task MoveWithinSpaceAsync(CurrentPrincipal principal, Guid nodeId, UpdateNodeCommand command, Action<int>? checkPurged,
        string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await UpdateCoreAsync(principal, new NodeId(nodeId), command, byAi: true, checkPurged, sourceAddress, ct);
            return 0;
        });

    /// <summary>
    /// The authorization and rules of <see cref="MoveWithinSpaceAsync"/> without locks or changes, plus the Versions that would need
    /// confirmation. The answer may be stale: the execution decides again.
    /// </summary>
    public Task<MovePreview> PreviewMoveAsync(CurrentPrincipal principal, Guid nodeId, Guid? parentId, string? name, string? sourceAddress,
        CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            var id = new NodeId(nodeId);
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var newName = name is null ? (NodeName?)null : NodeName.Create(name);
            var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            await RequireVisibleAsync(principal, NodeActions.Move, nodeId, sourceAddress, ct);
            var renames = newName is { } n && n.Value != node.Name.Value;
            var destination = node.ParentId ?? id;
            var affected = 0;
            if (parentId is { } wanted && wanted != node.ParentId?.Value)
            {
                var target = await nodes.GetAsync(new NodeId(wanted), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                await RequireVisibleAsync(principal, NodeActions.Write, wanted, sourceAddress, ct);
                await RefuseDeviceRootAsync(id, ct);
                await RefuseDeviceRootAsync(target.Id, ct);
                if (target.SpaceId != node.SpaceId)
                    throw new NodeException(NodeErrorCodes.CrossSpaceMoveNotAllowed);
                var ancestors = (await nodes.GetAncestorsAsync(target.Id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
                var stats = await nodes.GetSubtreeStatsAsync(id, ct);
                TreePolicy.ValidateMove(node, target, ancestors, settings.Current.MaxNodeDepth, stats.Height, stats.HasDeviceRoot, null);
                if (renames)
                    TreePolicy.ValidateRename(node);
                destination = target.Id;
                affected = await CountPurgedByMoveAsync(node, await RequiredSpaceAsync(node.SpaceId, ct), node.ParentId ?? id, target.Id,
                    await RequiredSpaceAsync(target.SpaceId, ct), ct);
            }
            else
            {
                await RefuseDeviceRootAsync(id, ct);
                TreePolicy.ValidateRename(node);
            }
            return new MovePreview(node, destination, newName?.Value ?? node.Name.Value, affected);
        });

    /// <summary>A DeviceRoot and what it contains are read-only for an AI (mcp.md 4).</summary>
    private async Task RefuseDeviceRootAsync(NodeId id, CancellationToken ct)
    {
        if ((await nodes.GetAncestorsAsync(id, ct)).Any(a => a.Node.Kind == NodeKind.DeviceRoot))
            throw new NodeException(NodeErrorCodes.DeviceRootReadOnlyForAi);
    }

    /// <summary>A denial on a Node the principal cannot read says the Node does not exist.</summary>
    private async Task RequireVisibleAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(await guard.CanReadAsync(principal, nodeId, ct) ? access.ErrorCode! : NodeErrorCodes.NodeNotFound);
    }

    private async Task<Space> RequiredSpaceAsync(SpaceId id, CancellationToken ct) =>
        await spaces.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);

    /// <summary>A moved Node with its own policy keeps it: nothing it contains inherits the destination's.</summary>
    private async Task<int> CountPurgedByMoveAsync(Node node, Space source, NodeId oldParent, NodeId target, Space destination, CancellationToken ct)
    {
        if (await overrides.GetAsync(node.Id, ct) is not null)
            return 0;
        var previous = await overrides.FindNearestAsync(oldParent, ct) ?? source.Versioning;
        var next = await overrides.FindNearestAsync(target, ct) ?? destination.Versioning;
        return PolicyChange.IsStricter(previous, next) ? await versions.CountRetentionCandidatesAsync(node.Id, next, time.GetUtcNow(), ct) : 0;
    }

    private async Task UpdateCoreAsync(CurrentPrincipal principal, NodeId id, UpdateNodeCommand command, bool byAi, Action<int>? checkPurged,
        string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var name = command.Name is null ? (NodeName?)null : NodeName.Create(command.Name);
        Outcome? outcome = null;
        for (var attempt = 1; ; attempt++)
        {
            var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            // Every attempt: a retry after somebody else moved the Node must not reuse the authorization of its previous position.
            var move = await RequireAsync(principal, NodeActions.Move, id.Value, sourceAddress, ct);

            Node? target = null;
            DecisionBasis? deleteBasis = null;
            var deleteAllowed = false;
            if (command.ParentId is { } parentId && parentId != node.ParentId?.Value)
            {
                target = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                // Nothing about the destination is said until everything is authorized: rules, state, size and quota come under the locks.
                if (target.SpaceId != node.SpaceId && !byAi)
                {
                    var delete = await guard.RequireAsync(principal, NodeActions.Delete, id.Value, sourceAddress, ct);
                    if (!delete.IsAllowed)
                        throw new NodeException(await guard.CanReadAsync(principal, parentId, ct) ? delete.ErrorCode! : NodeErrorCodes.NodeNotFound);
                    (deleteAllowed, deleteBasis) = (true, delete.Basis);
                }
                await RequireAsync(principal, NodeActions.Write, parentId, sourceAddress, ct);
                if (byAi && target.SpaceId != node.SpaceId)
                    throw new NodeException(NodeErrorCodes.CrossSpaceMoveNotAllowed);
            }

            var authorized = new Authorized(deleteAllowed, move.Basis == DecisionBasis.AdminAssignment || deleteBasis == DecisionBasis.AdminAssignment);
            Applied result;
            try
            {
                if (target is not null && target.SpaceId != node.SpaceId)
                    await RejectBeforeLockingAsync(node, target, authorized, ct);
                result = await unitOfWork.ExecuteAsync(
                    token => ApplyAsync(id, name, target?.Id, command.ParentId is { } p ? new NodeId(p) : null, command.Confirm, byAi, checkPurged, authorized, token), ct);
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.MoveRequiresSuperadmin)
            {
                await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.AccessDenied,
                    AuditOutcome.Denied, id.Value, null, new Dictionary<string, string> { ["action"] = NodeActions.Move, ["reason"] = e.Code }, sourceAddress), ct);
                throw;
            }
            catch (QuotaRejectedException e)
            {
                await new QuotaRejectionReport(audit, unitOfWork, counters, events, time).ReportAsync(principal, e.Rejection, ct);
                throw new NodeException(StorageErrorCodes.QuotaExceeded, "The destination Space has not enough quota left.")
                {
                    Extensions = new Dictionary<string, object?>
                    {
                        ["scope"] = "space",
                        ["requiredBytes"] = e.Rejection.Size,
                        ["availableBytes"] = e.AvailableBytes,
                    },
                };
            }
            if (!result.Restart)
            {
                outcome = result.Outcome;
                break;
            }
            // Under the lock the Node was somewhere else than where it was read, and parentId is not where it is now: decide again with
            // the fresh parent, which authorizes 'write' on the destination (the movement path).
            if (attempt >= MaxAttempts)
                throw new NodeException(NodeErrorCodes.ConcurrentUpdate, "The Node keeps changing place: try again.");
        }

        if (outcome is null)
            return;

        var at = time.GetUtcNow();
        var who = NodeAccessGuard.ToAuditPrincipal(principal);
        if (outcome.Moved)
        {
            var details = new Dictionary<string, string> { ["oldParentId"] = outcome.OldParent.ToString(), ["newParentId"] = outcome.NewParent.ToString(), ["name"] = outcome.NewName };
            if (outcome.Transfer is { } transfer)
            {
                details["crossSpace"] = "true";
                details["fromSpaceId"] = outcome.OldSpace.ToString();
                details["toSpaceId"] = outcome.NewSpace.ToString();
                details["movedNodes"] = transfer.Nodes.ToString(CultureInfo.InvariantCulture);
                details["bytes"] = transfer.Bytes.ToString(CultureInfo.InvariantCulture);
            }
            var moved = new AuditRecord(at, who, StorageAuditActions.NodeMoved, AuditOutcome.Succeeded, id.Value, null, details, sourceAddress);
            await audit.RecordAsync(outcome.CrossedSpaces ? moved with { SpaceId = outcome.OldSpace.Value } : moved, CancellationToken.None);
            if (outcome.CrossedSpaces)
                await audit.RecordAsync(moved with { Action = StorageAuditActions.NodeMovedIn, SpaceId = outcome.NewSpace.Value }, CancellationToken.None);
            await events.PublishAsync(new NodeMoved(id.Value, outcome.OldParent.Value, outcome.NewParent.Value)
            {
                OldSpaceId = outcome.OldSpace.Value,
                NewSpaceId = outcome.NewSpace.Value,
            }, CancellationToken.None);
            foreach (var warning in outcome.Warnings)
                await events.PublishAsync(warning, CancellationToken.None);
        }
        if (outcome.Renamed)
        {
            await audit.RecordAsync(new AuditRecord(at, who, StorageAuditActions.NodeRenamed, AuditOutcome.Succeeded, id.Value, null,
                new Dictionary<string, string> { ["oldName"] = outcome.OldName, ["newName"] = outcome.NewName }, sourceAddress), CancellationToken.None);
            await events.PublishAsync(new NodeRenamed(id.Value, outcome.OldName, outcome.NewName), CancellationToken.None);
        }
    }

    /// <summary>
    /// The rejections of a move between Spaces that would otherwise lock a whole tree to say no (storage.md 12.1): the owner rule first, so that
    /// who may not take the tree elsewhere hears that and not its size, then a count that stops one past the maximum. Both are decided again under
    /// the locks.
    /// </summary>
    private async Task RejectBeforeLockingAsync(Node node, Node target, Authorized authorized, CancellationToken ct)
    {
        var source = await spaces.GetAsync(node.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var destination = await spaces.GetAsync(target.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        TreePolicy.EnsureMoveKeepsOwner(authorized.ByAdminAssignment, source.OwnerUserId, destination.OwnerUserId);
        var max = settings.Current.CrossSpaceMoveMaxNodes;
        if (await nodes.CountSubtreeAsync(node.Id, max + 1, ct) > max)
            throw TooLarge();
    }

    private static NodeException TooLarge() => new(StorageErrorCodes.MoveTooLarge, "The folder has too many Nodes to move to another Space.");

    private readonly record struct Applied(Outcome? Outcome, bool Restart = false);

    /// <summary>What was authorized before the transaction: it is only valid while the move keeps or crosses Spaces as it was decided.</summary>
    private readonly record struct Authorized(bool Delete, bool ByAdminAssignment);

    /// <summary>Carries the rejection of the destination's quota out of the transaction, so that it rolls back before it is reported.</summary>
    private sealed class QuotaRejectedException(QuotaRejection rejection, long availableBytes) : Exception
    {
        public QuotaRejection Rejection { get; } = rejection;
        public long AvailableBytes { get; } = availableBytes;
    }

    /// <summary>
    /// Decides under the locks, with the Node as it is now. <paramref name="wanted"/> is the <c>parentId</c> of the request: if the Node is not
    /// under it and no destination was authorized (it was under it when it was read), the request has to be decided again.
    /// Nothing to change is a null outcome.
    /// </summary>
    private Task<Applied> ApplyAsync(NodeId id, NodeName? newName, NodeId? targetId, NodeId? wanted, bool confirm, bool byAi,
        Action<int>? checkPurged, Authorized authorized, CancellationToken ct)
    {
        Node? locked = null;
        return TreeLockRevalidation.ExecuteAsync(nodes, unitOfWork, settings.Current.TreeLockRevalidationAttempts,
            targetId is { } t ? [id, t] : [id],
            async token =>
            {
                if (targetId is null)
                    locked = await nodes.LockForUpdateAsync(id, token);
                else
                    await nodes.LockSubtreeForUpdateAsync(id, token);
            },
            token => ApplyLockedAsync(id, locked, newName, targetId, wanted, confirm, byAi, checkPurged, authorized, token), ct);
    }

    private async Task<Applied> ApplyLockedAsync(NodeId id, Node? locked, NodeName? newName, NodeId? targetId, NodeId? wanted, bool confirm,
        bool byAi, Action<int>? checkPurged, Authorized authorized, CancellationToken ct)
    {
        var node = (targetId is null ? locked : await nodes.GetAsync(id, ct)) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (targetId is null && wanted is { } w && node.ParentId != w)
            return new Applied(null, Restart: true);
        if (byAi)
            await RefuseDeviceRootAsync(id, ct);

        var now = time.GetUtcNow();
        var oldParent = node.ParentId ?? id;
        var oldName = node.Name;
        var name = newName ?? oldName;
        var renames = name.Value != oldName.Value;

        if (targetId is { } destination && destination != node.ParentId)
        {
            var target = await nodes.LockParentForInsertAsync(destination, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            if (byAi)
                await RefuseDeviceRootAsync(target.Id, ct);
            // Both Spaces were revalidated under their locks: the destination may be in another one than when it was authorized.
            var sourceSpace = node.SpaceId;
            var crosses = target.SpaceId != sourceSpace;
            if (crosses && byAi)
                throw new NodeException(NodeErrorCodes.CrossSpaceMoveNotAllowed);
            if (crosses && !authorized.Delete)
                return new Applied(null, Restart: true);
            if (checkPurged is not null && !crosses)
            {
                var space = await RequiredSpaceAsync(sourceSpace, ct);
                checkPurged(await CountPurgedByMoveAsync(node, space, oldParent, target.Id, space, ct));
            }
            var ancestors = (await nodes.GetAncestorsAsync(target.Id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
            var sourceAncestors = crosses ? (await nodes.GetAncestorsAsync(id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList() : null;
            var stats = await nodes.GetSubtreeStatsAsync(id, ct);
            node.MoveTo(target, ancestors, settings.Current.MaxNodeDepth, now, stats.Height, stats.HasDeviceRoot, sourceAncestors);
            if (renames)
                node.Rename(name, now);
            var outcome = new Outcome(id, oldParent, target.Id, oldName.Value, name.Value) { OldSpace = sourceSpace, NewSpace = target.SpaceId };
            if (!crosses)
            {
                if (!confirm)
                    await RequireConfirmationIfStricterAsync(node, sourceSpace, oldParent, target, null, ct);
                await nodes.MoveAsync(id, target.Id, name, ct);
                return new Applied(outcome);
            }

            var source = await spaces.GetAsync(sourceSpace, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var destinationSpace = await spaces.GetAsync(target.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            TreePolicy.EnsureMoveKeepsOwner(authorized.ByAdminAssignment, source.OwnerUserId, destinationSpace.OwnerUserId);
            var transfer = await nodes.GetSubtreeTransferAsync(id, ct);
            if (transfer.Nodes > settings.Current.CrossSpaceMoveMaxNodes)
                throw TooLarge();
            if (transfer.PurgeInProgress)
                throw new NodeException(StorageErrorCodes.PurgeInProgress);
            if (!confirm)
                await RequireConfirmationIfStricterAsync(node, sourceSpace, oldParent, target, transfer, ct);
            var warnings = await TransferUsageAsync(source, destinationSpace, transfer.Bytes, ct);
            await nodes.MoveAsync(id, target.Id, name, ct);
            return new Applied(outcome with { Transfer = transfer, Warnings = warnings });
        }

        if (!renames)
        {
            TreePolicy.ValidateRename(node); // a root or trashed Node is reported even when there is nothing to change
            return new Applied(null);
        }
        node.Rename(name, now);
        await nodes.RenameAsync(id, name, ct);
        return new Applied(new Outcome(id, oldParent, oldParent, oldName.Value, name.Value) { OldSpace = node.SpaceId, NewSpace = node.SpaceId });
    }

    /// <summary>
    /// The subtree inherits the policy of its new parent. If it keeps less history than the old one and the next retention pass would purge
    /// Versions because of it, the caller must confirm (decision local to storage.md 6.4; same criterion as 0059). Between Spaces the trash of
    /// the destination counts too: a shorter one expires the trashed Nodes earlier (storage.md 12.1, rule 6).
    /// </summary>
    private async Task RequireConfirmationIfStricterAsync(Node node, SpaceId sourceSpace, NodeId oldParent, Node target, SubtreeTransfer? transfer,
        CancellationToken ct)
    {
        var source = await spaces.GetAsync(sourceSpace, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var destination = await spaces.GetAsync(target.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var trashed = transfer is null ? 0 : TreePolicy.TrashedExpiringEarlier(source.TrashDays, destination.TrashDays, transfer.TrashedNodes);
        var affected = await CountPurgedByMoveAsync(node, source, oldParent, target.Id, destination, ct);
        if (affected == 0 && trashed == 0)
            return;
        var extensions = new Dictionary<string, object?> { ["affectedVersions"] = affected };
        if (transfer is not null)
            extensions["affectedTrashedNodes"] = trashed;
        throw new NodeException(NodeErrorCodes.ConfirmationRequired, "The destination keeps less history: confirm to apply it.") { Extensions = extensions };
    }

    /// <summary>
    /// The bytes of the subtree leave one Space and enter the other; the quota of each user does not change. The counters are locked in Id order
    /// (level 5 of storage.md 6.4) and the destination admits them as any other write (storage.md 2.7).
    /// </summary>
    private async Task<IReadOnlyList<QuotaThresholdReached>> TransferUsageAsync(Space source, Space destination, long bytes, CancellationToken ct)
    {
        var from = UsageScope.ForSpace(source.Id);
        var to = UsageScope.ForSpace(destination.Id);
        await counters.LockAsync([.. new[] { from, to }.OrderBy(s => s.Id.ToString("D"), StringComparer.Ordinal)], true, ct);
        var added = await counters.TryAddAsync(to, bytes, destination.QuotaBytes, ct);
        if (added.Exceeded)
        {
            var limit = destination.QuotaBytes ?? 0;
            var current = await counters.GetAsync(to, ct);
            throw new QuotaRejectedException(new QuotaRejection(to, added.BeforeBytes, limit, bytes), Math.Max(0, limit - current.UsedBytes - current.ReservedBytes));
        }
        var subtracted = await counters.SubtractAsync(from, bytes, ct);

        var warnings = new List<QuotaThresholdReached>();
        foreach (var (scope, quota, change, delta) in new[] { (from, source.QuotaBytes, subtracted, -bytes), (to, destination.QuotaBytes, added, bytes) })
        {
            if (quota is not { } limit)
                continue;
            var warned = (await counters.GetAsync(scope, ct)).WarnedThreshold;
            var evaluation = new UsageCounter(change.BeforeBytes, limit, warned).Evaluate(delta);
            if (evaluation.NewWarnedThreshold != warned)
                await counters.SetWarnedAsync(scope, evaluation.NewWarnedThreshold, ct);
            if (evaluation.ThresholdReached is { } percent)
                warnings.Add(new QuotaThresholdReached("space", scope.Id, percent, change.AfterBytes, limit));
        }
        return warnings;
    }

    private async Task<NodeAccessResult> RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        return access;
    }
}
