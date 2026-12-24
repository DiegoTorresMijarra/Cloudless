using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DomainPrincipalType = DeviceCloud.Storage.Domain.PrincipalType;

namespace DeviceCloud.Storage.Application.Versions;

/// <summary>A versioning policy as the adapters see it (a missing <c>Enabled</c> is <c>invalid_policy</c>, decided after the existence and permission checks), plus whether the request accepts that it keeps less history (<see cref="Confirm"/>).</summary>
public sealed record SetVersioningCommand(bool? Enabled, int? MaxVersions, int? MaxAgeDays, bool Confirm = false);

/// <summary>Answer of <c>GET /api/nodes/{id}/versioning</c>: the override of the Node itself, the effective policy and the Node it comes from (null: the Space's).</summary>
public sealed record VersioningOverrideView(VersioningView? Override, VersioningView Effective, Guid? InheritedFromNodeId);

/// <summary>
/// Versioning policy of a Space and overrides per folder (issue 0059, storage.md 2.5, 5.2, 6.4). Changing a policy that keeps less history asks
/// for <c>confirm</c>; without it the answer is <c>409 confirmation_required</c> with <c>affectedVersions</c>, the Versions the next retention pass
/// would purge under the new policy (the same count and criterion as the move of 0053). Applying the retention is 0060.
/// </summary>
/// <remarks>
/// Locks (storage.md 6.4): every change takes <see cref="INodeRepository.LockTreeAsync"/> of the Space first, which serializes it with moves, trash
/// and restore, so the policy it compares with and the Versions it counts are the ones the change will find. A Space change then writes the Space
/// row (level 2) with optimistic concurrency: another writer in between is a <see cref="StorageConcurrencyException"/> (<c>409 concurrent_update</c>).
/// The Node is read, not locked: nothing that could trash or move it runs while the Space lock is held. The Space row of a Space change is read
/// again after the lock with <see cref="ISpaceRepository.GetForUpdateAsync"/> (<c>FOR NO KEY UPDATE</c>): a copy read before the transaction would be old.
/// </remarks>
public sealed class VersioningPolicies(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuthorizationQueries authorizationQueries,
    IAuditLog audit,
    TimeProvider time)
{
    private const string SpaceNotFound = SpaceErrorCodes.SpaceNotFound;

    // ---- the Space -----------------------------------------------------------------------------------------------------------

    /// <summary><c>PUT /api/spaces/{id}/versioning</c>: needs <c>admin</c> on the root Node of the Space.</summary>
    public Task SetSpaceAsync(CurrentPrincipal principal, Guid spaceId, SetVersioningCommand command, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var space = await spaces.GetAsync(new SpaceId(spaceId), ct) ?? throw new NodeException(SpaceNotFound);
            await RequireAsync(principal, NodeActions.Admin, space.RootNodeId.Value, sourceAddress, ct);
            RequireNotDeleting(space);
            var policy = PolicyOf(command);

            var now = time.GetUtcNow();
            var previous = await unitOfWork.ExecuteAsync<VersioningPolicy?>(async token =>
            {
                await nodes.LockTreeAsync(space.Id, token);
                // The row is locked and read again: the copy read before the transaction may be tracked and old (review of 0059).
                var current = await spaces.GetForUpdateAsync(space.Id, token) ?? throw new NodeException(SpaceNotFound);
                RequireNotDeleting(current);
                var before = current.Versioning;
                if (before == policy)
                    return null; // nothing to change: no write and no audit entry
                if (!command.Confirm && PolicyChange.IsStricter(before, policy))
                {
                    // A root with its own override shields the whole tree: the Space's policy reaches nobody (decision local, 0059).
                    var affected = await overrides.GetAsync(current.RootNodeId, token) is null
                        ? await versions.CountRetentionCandidatesAsync(current.RootNodeId, policy, now, token)
                        : 0;
                    throw ConfirmationRequired(affected);
                }
                current.SetVersioning(policy, now);
                await spaces.UpdateAsync(current, token);
                return before;
            }, ct);

            if (previous is not null)
                await audit.RecordAsync(new AuditRecord(now, NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.SpaceVersioningChanged,
                    AuditOutcome.Succeeded, space.RootNodeId.Value, space.Id.Value, Change(previous, policy), sourceAddress), ct);
            return 0;
        });

    // ---- overrides per folder ------------------------------------------------------------------------------------------------

    /// <summary><c>GET /api/nodes/{id}/versioning</c>: needs <c>read</c>. Only a <c>Folder</c> or <c>DeviceRoot</c> has a policy to show.</summary>
    public Task<VersioningOverrideView> GetOverrideAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var (node, basis) = await LoadFolderAsync(principal, NodeActions.Read, nodeId, sourceAddress, ct);
            var own = await overrides.GetAsync(node.Id, ct);
            var nearest = own ?? await overrides.FindNearestOverrideAsync(node.Id, ct);
            var policy = nearest?.Policy
                ?? (await spaces.GetAsync(node.SpaceId, ct))?.Versioning
                ?? throw new NodeException(SpaceNotFound);
            // The Node the policy comes from is an ancestor: it is only named if the principal can read it (storage.md 12.2).
            var inheritedFrom = nearest?.NodeId.Value;
            if (inheritedFrom is { } source && source != nodeId && !NodeAccessGuard.CoversAncestors(basis)
                && (await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, [source], ct)).GetValueOrDefault(source) is not AuthorizationDecision.Allowed)
                inheritedFrom = null;
            return new VersioningOverrideView(own is null ? null : ViewOf(own.Policy), ViewOf(policy), inheritedFrom);
        });

    /// <summary><c>PUT /api/nodes/{id}/versioning</c>: needs <c>admin</c> on the Node. The override replaces the whole policy of the Space.</summary>
    public Task SetOverrideAsync(CurrentPrincipal principal, Guid nodeId, SetVersioningCommand command, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var (node, _) = await LoadFolderAsync(principal, NodeActions.Admin, nodeId, sourceAddress, ct);
            var policy = PolicyOf(command);
            var now = time.GetUtcNow();
            var by = new PrincipalRef(Enum.Parse<DomainPrincipalType>(principal.Type.ToString()), principal.PrincipalId, new UserId(principal.UserId));

            var spaceId = node.SpaceId;
            var previous = await unitOfWork.ExecuteAsync(token => LockedFolderAsync<VersioningPolicy?>(node, async (current, space, token) =>
            {
                spaceId = current.SpaceId;
                var existing = await overrides.GetAsync(current.Id, token);
                if (existing?.Policy == policy)
                    return null; // nothing to change
                // What the subtree has today: its own override, or what it inherits (a Node that has one is its own nearest).
                var before = await overrides.FindNearestAsync(current.Id, token) ?? space.Versioning;
                if (!command.Confirm && PolicyChange.IsStricter(before, policy))
                    throw ConfirmationRequired(await versions.CountRetentionCandidatesAsync(current.Id, policy, now, token));
                await overrides.SetAsync(new NodeVersioningOverride(current.Id, policy, now, by), token);
                return before;
            }, token), ct);

            if (previous is not null)
            {
                var details = Change(previous, policy);
                details["spaceId"] = spaceId.Value.ToString();
                await audit.RecordAsync(new AuditRecord(now, NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.VersioningOverrideSet,
                    AuditOutcome.Succeeded, node.Id.Value, null, details, sourceAddress), ct);
            }
            return 0;
        });

    /// <summary><c>DELETE /api/nodes/{id}/versioning</c>: needs <c>admin</c> on the Node. The subtree inherits again; removing what does not exist is not an error.</summary>
    public Task RemoveOverrideAsync(CurrentPrincipal principal, Guid nodeId, bool confirm, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
            var (node, _) = await LoadFolderAsync(principal, NodeActions.Admin, nodeId, sourceAddress, ct);
            var now = time.GetUtcNow();

            var spaceId = node.SpaceId;
            var removed = await unitOfWork.ExecuteAsync(token => LockedFolderAsync<Removed?>(node, async (current, space, token) =>
            {
                spaceId = current.SpaceId;
                var existing = await overrides.GetAsync(current.Id, token);
                if (existing is null)
                    return null;
                var inherited = (current.ParentId is { } parent ? await overrides.FindNearestAsync(parent, token) : null) ?? space.Versioning;
                if (!confirm && PolicyChange.IsStricter(existing.Policy, inherited))
                    throw ConfirmationRequired(await versions.CountRetentionCandidatesAsync(current.Id, inherited, now, token));
                await overrides.RemoveAsync(current.Id, token);
                return new Removed(existing.Policy, inherited);
            }, token), ct);

            if (removed is not null)
            {
                var details = Change(removed.Previous, removed.Inherited);
                details["spaceId"] = spaceId.Value.ToString();
                await audit.RecordAsync(new AuditRecord(now, NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.VersioningOverrideRemoved,
                    AuditOutcome.Succeeded, node.Id.Value, null, details, sourceAddress), ct);
            }
            return 0;
        });

    private sealed record Removed(VersioningPolicy Previous, VersioningPolicy Inherited);

    // ---- helpers -------------------------------------------------------------------------------------------------------------

    /// <summary>Order: the Node exists, the principal may do <paramref name="action"/> on it, and only then is it a Folder or DeviceRoot (nothing is learned without the permission).</summary>
    private async Task<(Node Node, DecisionBasis? Basis)> LoadFolderAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var basis = await RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (node.Kind == NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFolder, "Only a folder or a DeviceRoot has a versioning policy.");
        return (node, basis);
    }

    /// <summary>
    /// Takes the lock of the Space tree (revalidated, issue 0178) and reads the Node and its Space again for <paramref name="act"/>: a Node that is
    /// in the trash (or gone), or in a Space that is being deleted, when the lock is held cannot be changed. The Space is only read (overrides do
    /// not write it), so its row is not locked.
    /// </summary>
    private Task<T> LockedFolderAsync<T>(Node read, Func<Node, Space, CancellationToken, Task<T>> act, CancellationToken ct) =>
        TreeLockRevalidation.ExecuteAsync(nodes, unitOfWork, settings.Current.TreeLockRevalidationAttempts, [read.Id],
            _ => Task.CompletedTask,
            async token =>
            {
                var node = await nodes.GetAsync(read.Id, token) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
                var space = await spaces.GetAsync(node.SpaceId, token) ?? throw new NodeException(SpaceNotFound);
                RequireNotDeleting(space);
                if (node.IsTrashed)
                    throw new NodeException(StorageErrorCodes.NodeInTrash, "The folder is in the trash.");
                return await act(node, space, token);
            }, ct);

    private static VersioningPolicy PolicyOf(SetVersioningCommand command) =>
        VersioningPolicy.Create(command.Enabled ?? throw new NodeException(StorageErrorCodes.InvalidPolicy, "enabled is required."), command.MaxVersions, command.MaxAgeDays);

    private async Task<DecisionBasis?> RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        return access.Basis;
    }

    private static void RequireNotDeleting(Space space)
    {
        if (space.State == SpaceState.Deleting)
            throw new NodeException(SpaceErrorCodes.SpaceDeleting, "The Space is being deleted.");
    }

    private static NodeException ConfirmationRequired(int affectedVersions) =>
        new(NodeErrorCodes.ConfirmationRequired, "The new policy keeps less history: confirm to apply it.")
        {
            Extensions = new Dictionary<string, object?> { ["affectedVersions"] = affectedVersions },
        };

    private static VersioningView ViewOf(VersioningPolicy p) => new(p.Enabled, p.MaxVersions, p.MaxAgeDays);

    private static Dictionary<string, string> Change(VersioningPolicy previous, VersioningPolicy next) => new()
    {
        ["previousEnabled"] = Flag(previous.Enabled),
        ["previousMaxVersions"] = Limit(previous.MaxVersions),
        ["previousMaxAgeDays"] = Limit(previous.MaxAgeDays),
        ["enabled"] = Flag(next.Enabled),
        ["maxVersions"] = Limit(next.MaxVersions),
        ["maxAgeDays"] = Limit(next.MaxAgeDays),
    };

    private static string Flag(bool value) => value ? "true" : "false";

    private static string Limit(int? value) => value?.ToString() ?? "none";
}
