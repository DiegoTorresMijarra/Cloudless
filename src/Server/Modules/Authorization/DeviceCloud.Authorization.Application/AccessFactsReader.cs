using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// The one place that turns a <see cref="CurrentPrincipal"/> and a Node into the facts of <see cref="AccessEvaluator"/> (authorization.md 5.1): the
/// principal mapping, the admin assignments (Q53) and the consistent read of groups and ACEs along the path (5.4). Shared by
/// <see cref="AuthorizationService"/> (cached per request) and the ACL use cases (never cached: they re-read inside a transaction).
/// </summary>
internal sealed class AccessFactsReader(
    IStorageQueries storage,
    IIdentityQueries identity,
    INodeAclRepository acls,
    IGroupRepository groups,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationSettings settings,
    IAuthorizationRequestCache cache)
{
    /// <summary>The kind of principal and the facts that need no read.</summary>
    internal sealed record PrincipalShape(EvaluationInput Input, bool IsToken, bool IsDevice, AccessSessionKind Session, AccessRole Role)
    {
        public bool PwaUser => !IsToken && Session == AccessSessionKind.Pwa;
    }

    /// <summary>The facts read from the stores for a user of the PWA.</summary>
    internal sealed record PwaFacts(EvaluationInput Input, AclSlice Slice, IReadOnlyList<Guid> Ancestors, bool AssignedToOwner);

    /// <summary>
    /// What a mutation read from Storage and Identity before its transaction (authorization.md 7.10): the path and whether the owner has role <c>user</c>.
    /// Given back inside the transaction, the reader does not call either module again.
    /// </summary>
    internal sealed record PathHint(IReadOnlyList<Guid>? Ancestors, bool? OwnerIsUser);

    public static PrincipalShape ShapeOf(CurrentPrincipal principal, NodeLocation location, NodeActions action = NodeActions.None)
    {
        var isToken = principal.Type == PrincipalType.Token;
        var isDevice = principal.Type == PrincipalType.Device || principal.SessionKind == SessionKind.Device;
        var session = isDevice ? AccessSessionKind.Device
            : principal.SessionKind == SessionKind.OAuthClient ? AccessSessionKind.OAuthClient
            : AccessSessionKind.Pwa;
        var role = (AccessRole)(int)principal.Role;
        var input = new EvaluationInput
        {
            Principal = isToken ? PrincipalKind.Token : PrincipalKind.User,
            Session = session,
            UserId = principal.UserId,
            Role = role,
            Action = action,
            OwnerUserId = location.OwnerUserId,
        };
        return new PrincipalShape(input, isToken, isDevice, session, role);
    }

    /// <summary>
    /// Reads the admin assignments, the groups and the ACEs of the path for a user of the PWA. <paramref name="onlyGroups"/> replaces the groups of the
    /// user: it is how a group is explained as a principal (issue 0086), looking at its ACEs and no others.
    /// </summary>
    public async Task<PwaFacts> ReadPwaFactsAsync(PrincipalShape shape, NodeLocation location, Guid nodeId, bool useCache, CancellationToken ct,
        IReadOnlySet<Guid>? onlyGroups = null, PathHint? known = null)
    {
        var userId = shape.Input.UserId;
        var assignedToSpace = false;
        var assignedToOwner = false;
        if (shape.PwaUser && shape.Role == AccessRole.Admin)
        {
            assignedToSpace = await Cached(useCache, "assignment", (userId, AdminTargetType.Space, location.SpaceId),
                () => assignments.ExistsAsync(userId, AssignmentTarget.Space(location.SpaceId), ct));
            if (!assignedToSpace)
                assignedToOwner = await IsAssignedToOwnerAsync(userId, location.OwnerUserId, known?.OwnerIsUser, useCache, ct);
        }

        var (groupIds, slice, ancestors) = await ReadConsistentAsync(userId, nodeId, useCache, onlyGroups, known?.Ancestors, ct);
        var input = shape.Input with { AssignedToSpace = assignedToSpace, AssignedToOwner = assignedToOwner, GroupIds = groupIds, Path = slice.Nodes };
        return new PwaFacts(input, slice, ancestors, assignedToOwner);
    }

    /// <summary>Q53: an assignment over a user covers their Spaces only while that user has role <c>user</c>.</summary>
    private async Task<bool> IsAssignedToOwnerAsync(Guid admin, Guid ownerUserId, bool? knownOwnerIsUser, bool useCache, CancellationToken ct)
    {
        var ownerIsUser = knownOwnerIsUser ?? await Cached(useCache, "owner-role", ownerUserId,
            async () => await identity.GetUserSummaryAsync(ownerUserId, ct) is { Role: GlobalRole.User });
        return ownerIsUser
            && await Cached(useCache, "assignment", (admin, AdminTargetType.User, ownerUserId),
                () => assignments.ExistsAsync(admin, AssignmentTarget.User(ownerUserId), ct));
    }

    /// <summary>authorization.md 5.4: the path is read before and after the snapshot; if a move changed it, the read is repeated.</summary>
    private async Task<(IReadOnlySet<Guid> Groups, AclSlice Slice, IReadOnlyList<Guid> Ancestors)> ReadConsistentAsync(
        Guid userId, Guid nodeId, bool useCache, IReadOnlySet<Guid>? onlyGroups, IReadOnlyList<Guid>? fixedAncestors, CancellationToken ct)
    {
        if (fixedAncestors is not null)
        {
            // Inside a mutation transaction: the path was read before it and the double read before the commit guards it; no call to Storage here.
            var (fixedGroups, fixedSlice) = await ReadSnapshotAsync(userId, fixedAncestors, useCache, onlyGroups, ct);
            return (fixedGroups.ToHashSet(), fixedSlice, fixedAncestors);
        }

        var attempts = Math.Max(1, settings.Current.AncestorRecheckAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var before = await storage.GetAncestorIdsAsync(nodeId, ct);
            var (groupIds, slice) = await ReadSnapshotAsync(userId, before, useCache, onlyGroups, ct);
            var after = await storage.GetAncestorIdsAsync(nodeId, ct);
            if (before.SequenceEqual(after))
                return (groupIds.ToHashSet(), slice, before);
        }

        throw new AuthorizationBusyException($"The path of Node {nodeId} kept changing during {attempts} reads.");
    }

    private Task<(IReadOnlyCollection<Guid> Groups, AclSlice Slice)> ReadSnapshotAsync(
        Guid userId, IReadOnlyList<Guid> path, bool useCache, IReadOnlySet<Guid>? onlyGroups, CancellationToken ct) =>
        unitOfWork.ReadSnapshotAsync(async token =>
        {
            IReadOnlyCollection<Guid> ids = onlyGroups ?? (IReadOnlyCollection<Guid>)await Cached(useCache, "groups", userId, async () => await groups.ListGroupIdsOfUserAsync(userId, token));
            return (ids, await acls.GetSliceAsync(path, userId, ids, token));
        }, ct);

    private Task<T> Cached<T>(bool useCache, string name, object key, Func<Task<T>> factory) =>
        useCache ? cache.GetOrAddAsync(name, key, factory) : factory();
}
