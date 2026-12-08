using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using NodeActionCatalog = DeviceCloud.Authorization.Domain.NodeActionCatalog;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Authorization.Application;

/// <summary>
/// The definitive <see cref="IAuthorizationService"/> (ADR-0007, authorization.md 5.1, issue 0077). It only gathers the facts (Node location, path
/// with its ACEs, groups, admin assignments, Token scope, DeviceRoots) and hands them to the pure <see cref="AccessEvaluator"/>. A denial is a result.
/// </summary>
public sealed class AuthorizationService(
    IStorageQueries storage,
    IIdentityQueries identity,
    INodeAclRepository acls,
    IGroupRepository groups,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationSettings settings,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    TimeProvider time,
    IEnumerable<IDeviceReachContributor> reachContributors) : IAuthorizationService
{
    private sealed record DecisionKey(PrincipalType Type, Guid PrincipalId, Guid? SessionId, string Action, Guid NodeId);

    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!NodeActionCatalog.TryParse(action, out var flag))
            throw new ArgumentException($"'{action}' is not an action of the catalogue (ADR-0007).", nameof(action));

        return cache.GetOrAddAsync("decision", new DecisionKey(principal.Type, principal.PrincipalId, principal.SessionId, action, nodeId),
            () => DecideAsync(principal, action, flag, nodeId, ct));
    }

    private async Task<AuthorizationDecision> DecideAsync(CurrentPrincipal principal, string action, NodeActions flag, Guid nodeId, CancellationToken ct)
    {
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return new AuthorizationDecision.Denied(DenialReason.NodeNotFound);

        var isToken = principal.Type == PrincipalType.Token;
        var isDevice = principal.Type == PrincipalType.Device || principal.SessionKind == SessionKind.Device;
        var session = isDevice ? AccessSessionKind.Device
            : principal.SessionKind == SessionKind.OAuthClient ? AccessSessionKind.OAuthClient
            : AccessSessionKind.Pwa;
        var role = (AccessRole)(int)principal.Role;
        var pwaUser = !isToken && session == AccessSessionKind.Pwa;

        var input = new EvaluationInput
        {
            Principal = isToken ? PrincipalKind.Token : PrincipalKind.User,
            Session = session,
            UserId = principal.UserId,
            Role = role,
            Action = flag,
            OwnerUserId = location.OwnerUserId,
        };

        // The sensitive actions never reach a Token, an OAuth client or a Device: no fact is worth reading.
        if ((isToken || session != AccessSessionKind.Pwa) && NodeActionCatalog.IsSensitive(flag))
            return await MapAsync(AccessEvaluator.Evaluate(input), location, nodeId, action, principal, null, ct);

        if (isToken)
        {
            var scope = principal.Scope;
            var scopeActions = scope is { ScopeNodeIds.Count: > 0 } ? ParseKnown(scope.ScopeActions) : NodeActions.None;
            input = input with
            {
                TokenScopeActions = scopeActions,
                InTokenScope = (scopeActions & flag) != 0 && await storage.IsInSubtreeAsync(nodeId, scope!.ScopeNodeIds.ToArray(), ct),
            };
        }
        else if (isDevice)
        {
            // Reach = DeviceRoots of the Device united with the roots of every contributor (authorization.md 3.3, 5.1 step 3).
            var roots = (await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct)).ToHashSet();
            foreach (var contributor in reachContributors)
                roots.UnionWith(await contributor.GetReachRootsAsync(principal.PrincipalId, ct));
            input = input with { InDeviceReach = roots.Count > 0 && await storage.IsInSubtreeAsync(nodeId, roots.ToArray(), ct) };
        }

        // Without ACL facts the evaluator already answers the filters, the superadmin and the owner; only an ACL denial needs more.
        var early = AccessEvaluator.Evaluate(input);
        if (early is EvaluationResult.Allowed
            || early is EvaluationResult.Denied { Reason: AccessDenialReason.SensitiveActionNotAllowed or AccessDenialReason.OutOfTokenScope or AccessDenialReason.OutOfDeviceReach })
            return await MapAsync(early, location, nodeId, action, principal, null, ct);

        var assignedToSpace = false;
        var assignedToOwner = false;
        if (pwaUser && role == AccessRole.Admin)
        {
            assignedToSpace = await cache.GetOrAddAsync("assignment", (principal.UserId, AdminTargetType.Space, location.SpaceId),
                () => assignments.ExistsAsync(principal.UserId, AssignmentTarget.Space(location.SpaceId), ct));
            if (!assignedToSpace)
                assignedToOwner = await IsAssignedToOwnerAsync(principal.UserId, location.OwnerUserId, ct);
        }

        var (groupIds, slice) = await ReadConsistentAsync(principal.UserId, nodeId, ct);
        input = input with { AssignedToSpace = assignedToSpace, AssignedToOwner = assignedToOwner, GroupIds = groupIds, Path = slice.Nodes };
        return await MapAsync(AccessEvaluator.Evaluate(input), location, nodeId, action, principal, assignedToOwner ? location.OwnerUserId : null, ct);
    }

    /// <summary>Q53: an assignment over a user covers their Spaces only while that user has role <c>user</c>.</summary>
    private async Task<bool> IsAssignedToOwnerAsync(Guid admin, Guid ownerUserId, CancellationToken ct)
    {
        var ownerIsUser = await cache.GetOrAddAsync("owner-role", ownerUserId,
            async () => await identity.GetUserSummaryAsync(ownerUserId, ct) is { Role: GlobalRole.User });
        return ownerIsUser
            && await cache.GetOrAddAsync("assignment", (admin, AdminTargetType.User, ownerUserId),
                () => assignments.ExistsAsync(admin, AssignmentTarget.User(ownerUserId), ct));
    }

    /// <summary>authorization.md 5.4: the path is read before and after the snapshot; if a move changed it, the read is repeated.</summary>
    private async Task<(IReadOnlySet<Guid> Groups, AclSlice Slice)> ReadConsistentAsync(Guid userId, Guid nodeId, CancellationToken ct)
    {
        var attempts = Math.Max(1, settings.Current.AncestorRecheckAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var before = await storage.GetAncestorIdsAsync(nodeId, ct);
            var (groupIds, slice) = await unitOfWork.ReadSnapshotAsync(async token =>
            {
                var ids = await cache.GetOrAddAsync("groups", userId, async () => await groups.ListGroupIdsOfUserAsync(userId, token));
                return (ids, await acls.GetSliceAsync(before, userId, ids, token));
            }, ct);
            var after = await storage.GetAncestorIdsAsync(nodeId, ct);
            if (before.SequenceEqual(after))
                return (groupIds.ToHashSet(), slice);
        }

        throw new AuthorizationBusyException($"The path of Node {nodeId} kept changing during {attempts} reads.");
    }

    private async Task<AuthorizationDecision> MapAsync(EvaluationResult result, NodeLocation location, Guid nodeId, string action,
        CurrentPrincipal principal, Guid? viaUserId, CancellationToken ct)
    {
        switch (result)
        {
            case EvaluationResult.Allowed allowed:
                var basis = (DecisionBasis)(int)allowed.Basis;
                if (basis == DecisionBasis.AdminAssignment)
                    await AuditAdminAccessAsync(principal, action, nodeId, location.SpaceId, viaUserId, ct);
                return new AuthorizationDecision.Allowed(basis == DecisionBasis.Superadmin) { Basis = basis };
            case EvaluationResult.Denied denied:
                return new AuthorizationDecision.Denied(denied.Reason switch
                {
                    AccessDenialReason.SensitiveActionNotAllowed => DenialReason.SensitiveActionNotAllowed,
                    AccessDenialReason.OutOfTokenScope => DenialReason.OutOfTokenScope,
                    AccessDenialReason.OutOfDeviceReach => DenialReason.OutOfDeviceReach,
                    AccessDenialReason.NoAce => DenialReason.NoAce,
                    AccessDenialReason.DeniedByAce => DenialReason.DeniedByAce,
                    _ => DenialReason.NotGrantedByAce,
                });
            default:
                throw new InvalidOperationException("Unknown evaluation result.");
        }
    }

    /// <summary>Q37: an admin's access through an assignment is audited (once per request, the decision is cached).</summary>
    private Task AuditAdminAccessAsync(CurrentPrincipal principal, string action, Guid nodeId, Guid spaceId, Guid? viaUserId, CancellationToken ct)
    {
        var details = new Dictionary<string, string>
        {
            ["spaceId"] = spaceId.ToString(),
            ["action"] = action,
            ["via"] = viaUserId is null ? "space" : "owner",
        };
        if (viaUserId is { } owner)
            details["viaUserId"] = owner.ToString();
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipalOf(principal), AuthorizationAuditActions.AdminAccess,
            AuditOutcome.Succeeded, nodeId, spaceId, details, null), ct);
    }

    private static AuditPrincipal AuditPrincipalOf(CurrentPrincipal p) => p.Type switch
    {
        PrincipalType.Device => AuditPrincipal.Device(p.PrincipalId, p.UserId),
        PrincipalType.Token => AuditPrincipal.Token(p.PrincipalId, p.UserId),
        _ => AuditPrincipal.User(p.UserId),
    };

    private static NodeActions ParseKnown(IEnumerable<string> names)
    {
        var mask = NodeActions.None;
        foreach (var name in names)
            if (NodeActionCatalog.TryParse(name, out var a)) mask |= a;
        return mask;
    }
}
