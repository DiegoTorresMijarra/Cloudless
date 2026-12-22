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

/// <summary>
/// Rename and move a Node inside its Space (issue 0053, storage.md 2.2, 5.2, 6.4). Only the Node row and <c>NodeClosure</c> change: Versions and
/// Blobs are never touched. Authorization: <c>move</c> on the Node, and <c>write</c> on the destination when the parent changes. The transaction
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

    private readonly IUsageCounterStore usage = counters;

    private sealed record Outcome(NodeId Node, NodeId OldParent, NodeId NewParent, string OldName, string NewName)
    {
        public bool Moved => OldParent != NewParent;
        public bool Renamed => OldName != NewName;
    }

    public Task UpdateAsync(CurrentPrincipal principal, Guid nodeId, UpdateNodeCommand command, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await UpdateCoreAsync(principal, new NodeId(nodeId), command, sourceAddress, ct);
            return 0;
        });

    private async Task UpdateCoreAsync(CurrentPrincipal principal, NodeId id, UpdateNodeCommand command, string? sourceAddress, CancellationToken ct)
    {
        var name = command.Name is null ? (NodeName?)null : NodeName.Create(command.Name);
        Outcome? outcome = null;
        for (var attempt = 1; ; attempt++)
        {
            var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            // Every attempt: a retry after somebody else moved the Node must not reuse the authorization of its previous position.
            await RequireAsync(principal, NodeActions.Move, id.Value, sourceAddress, ct);

            Node? target = null;
            if (command.ParentId is { } parentId && parentId != node.ParentId?.Value)
            {
                target = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                // Before authorizing the destination: another Space is a not-supported answer, not a permission one (Q38 belongs to E5).
                // Known leak, to be reviewed in E5: checking the Space before 'write' tells 404/409/403 apart by parentId.
                if (target.SpaceId != node.SpaceId)
                    throw new NodeException(StorageErrorCodes.CrossSpaceMoveNotSupported);
                await RequireAsync(principal, NodeActions.Write, parentId, sourceAddress, ct);
            }

            var result = await unitOfWork.ExecuteAsync(
                token => ApplyAsync(id, name, target?.Id, command.ParentId is { } p ? new NodeId(p) : null, command.Confirm, token), ct);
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
            await audit.RecordAsync(new AuditRecord(at, who, StorageAuditActions.NodeMoved, AuditOutcome.Succeeded, id.Value, null,
                new Dictionary<string, string> { ["oldParentId"] = outcome.OldParent.ToString(), ["newParentId"] = outcome.NewParent.ToString(), ["name"] = outcome.NewName }, sourceAddress), ct);
            await events.PublishAsync(new NodeMoved(id.Value, outcome.OldParent.Value, outcome.NewParent.Value), ct);
        }
        if (outcome.Renamed)
        {
            await audit.RecordAsync(new AuditRecord(at, who, StorageAuditActions.NodeRenamed, AuditOutcome.Succeeded, id.Value, null,
                new Dictionary<string, string> { ["oldName"] = outcome.OldName, ["newName"] = outcome.NewName }, sourceAddress), ct);
            await events.PublishAsync(new NodeRenamed(id.Value, outcome.OldName, outcome.NewName), ct);
        }
    }

    private readonly record struct Applied(Outcome? Outcome, bool Restart = false);

    /// <summary>
    /// Decides under the locks, with the Node as it is now. <paramref name="wanted"/> is the <c>parentId</c> of the request: if the Node is not
    /// under it and no destination was authorized (it was under it when it was read), the request has to be decided again.
    /// Nothing to change is a null outcome.
    /// </summary>
    private Task<Applied> ApplyAsync(NodeId id, NodeName? newName, NodeId? targetId, NodeId? wanted, bool confirm, CancellationToken ct)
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
            token => ApplyLockedAsync(id, locked, newName, targetId, wanted, confirm, token), ct);
    }

    private async Task<Applied> ApplyLockedAsync(NodeId id, Node? locked, NodeName? newName, NodeId? targetId, NodeId? wanted, bool confirm, CancellationToken ct)
    {
        var node = (targetId is null ? locked : await nodes.GetAsync(id, ct)) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        if (targetId is null && wanted is { } w && node.ParentId != w)
            return new Applied(null, Restart: true);

        var now = time.GetUtcNow();
        var oldParent = node.ParentId ?? id;
        var oldName = node.Name;
        var name = newName ?? oldName;
        var renames = name.Value != oldName.Value;

        if (targetId is { } destination && destination != node.ParentId)
        {
            var target = await nodes.LockParentForInsertAsync(destination, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            // Both Spaces were revalidated under their locks: the destination may be in another one than the Node.
            if (target.SpaceId != node.SpaceId)
                throw new NodeException(StorageErrorCodes.CrossSpaceMoveNotSupported);
            var ancestors = (await nodes.GetAncestorsAsync(target.Id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
            var stats = await nodes.GetSubtreeStatsAsync(id, ct);
            node.MoveTo(target, ancestors, settings.Current.MaxNodeDepth, now, stats.Height, stats.HasDeviceRoot);
            if (renames)
                node.Rename(name, now);
            if (!confirm)
                await RequireConfirmationIfStricterAsync(node, oldParent, target, now, ct);
            await nodes.MoveAsync(id, target.Id, name, ct);
            return new Applied(new Outcome(id, oldParent, target.Id, oldName.Value, name.Value));
        }

        if (!renames)
        {
            TreePolicy.ValidateRename(node); // a root or trashed Node is reported even when there is nothing to change
            return new Applied(null);
        }
        node.Rename(name, now);
        await nodes.RenameAsync(id, name, ct);
        return new Applied(new Outcome(id, oldParent, oldParent, oldName.Value, name.Value));
    }

    /// <summary>
    /// The subtree inherits the policy of its new parent. If it keeps less history than the old one and the next retention pass would purge
    /// Versions because of it, the caller must confirm (decision local to storage.md 6.4; same criterion as 0059).
    /// </summary>
    private async Task RequireConfirmationIfStricterAsync(Node node, NodeId oldParent, Node target, DateTimeOffset now, CancellationToken ct)
    {
        if (await overrides.GetAsync(node.Id, ct) is not null)
            return; // the moved Node has its own policy: nothing it contains inherits the destination's
        var space = await spaces.GetAsync(node.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var previous = await overrides.FindNearestAsync(oldParent, ct) ?? space.Versioning;
        var next = await overrides.FindNearestAsync(target.Id, ct) ?? space.Versioning;
        if (!PolicyChange.IsStricter(previous, next))
            return;
        var affected = await versions.CountRetentionCandidatesAsync(node.Id, next, now, ct);
        if (affected > 0)
            throw new NodeException(NodeErrorCodes.ConfirmationRequired, "The destination keeps less history: confirm to apply it.")
            {
                Extensions = new Dictionary<string, object?> { ["affectedVersions"] = affected },
            };
    }

    private async Task RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
    }
}
