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
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public const string ConfirmationRequired = "confirmation_required";
    public const string CrossSpaceMoveNotSupported = StorageErrorCodes.CrossSpaceMoveNotSupported;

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
        var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Move, id.Value, sourceAddress, ct);
        var name = command.Name is null ? (NodeName?)null : NodeName.Create(command.Name);

        Node? target = null;
        if (command.ParentId is { } parentId && parentId != node.ParentId?.Value)
        {
            target = await nodes.GetAsync(new NodeId(parentId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            // Before authorizing the destination: another Space is a not-supported answer, not a permission one (Q38 belongs to E5).
            if (target.SpaceId != node.SpaceId)
                throw new NodeException(StorageErrorCodes.CrossSpaceMoveNotSupported);
            await RequireAsync(principal, NodeActions.Write, parentId, sourceAddress, ct);
        }

        var outcome = await unitOfWork.ExecuteAsync(token => ApplyAsync(id, node.SpaceId, name, target?.Id, command.Confirm, token), ct);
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

    /// <summary>Returns null when, once the locks are taken, there is nothing to change.</summary>
    private async Task<Outcome?> ApplyAsync(NodeId id, SpaceId space, NodeName? newName, NodeId? targetId, bool confirm, CancellationToken ct)
    {
        await nodes.LockTreeAsync(space, ct);
        Node node;
        if (targetId is null)
            node = await nodes.LockForUpdateAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        else
        {
            await nodes.LockSubtreeForUpdateAsync(id, ct);
            node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        }

        var now = time.GetUtcNow();
        var oldParent = node.ParentId ?? id;
        var oldName = node.Name;
        var name = newName ?? oldName;
        var renames = name.Value != oldName.Value;

        if (targetId is { } destination && destination != node.ParentId)
        {
            var target = await nodes.LockParentForInsertAsync(destination, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            var ancestors = (await nodes.GetAncestorsAsync(target.Id, ct)).Where(a => a.Depth > 0).Select(a => a.Node).ToList();
            var stats = await nodes.GetSubtreeStatsAsync(id, ct);
            node.MoveTo(target, ancestors, settings.Current.MaxNodeDepth, now, stats.Height, stats.HasDeviceRoot);
            if (renames)
                node.Rename(name, now);
            if (!confirm)
                await RequireConfirmationIfStricterAsync(node, oldParent, target, now, ct);
            await nodes.MoveAsync(id, target.Id, name, ct);
            return new Outcome(id, oldParent, target.Id, oldName.Value, name.Value);
        }

        if (!renames)
        {
            TreePolicy.ValidateRename(node); // a root or trashed Node is reported even when there is nothing to change
            return null;
        }
        node.Rename(name, now);
        await nodes.RenameAsync(id, name, ct);
        return new Outcome(id, oldParent, oldParent, oldName.Value, name.Value);
    }

    /// <summary>
    /// The subtree inherits the policy of its new parent. If it keeps less history than the old one and the next retention pass would purge
    /// Versions because of it, the caller must confirm (decision local to storage.md 6.4; same criterion as 0059).
    /// </summary>
    private async Task RequireConfirmationIfStricterAsync(Node node, NodeId oldParent, Node target, DateTimeOffset now, CancellationToken ct)
    {
        var space = await spaces.GetAsync(node.SpaceId, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var previous = await overrides.FindNearestAsync(oldParent, ct) ?? space.Versioning;
        var next = await overrides.FindNearestAsync(target.Id, ct) ?? space.Versioning;
        if (!PolicyChange.IsStricter(previous, next))
            return;
        var affected = await versions.CountRetentionCandidatesAsync(node.Id, next, now, ct);
        if (affected > 0)
            throw new NodeException(ConfirmationRequired, "The destination keeps less history: confirm to apply it.")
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
