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
public sealed partial class AuthorizationService(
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
    IEnumerable<IDeviceReachContributor> reachContributors) : IAuthorizationService, IAuthorizationQueries
{
    private readonly AccessFactsReader facts = new(storage, identity, acls, groups, assignments, unitOfWork, settings, cache);

    /// <summary>A client grant changes what a principal reaches, so it is part of the key: two grants never share a decision.</summary>
    private sealed record DecisionKey(PrincipalType Type, Guid PrincipalId, Guid? SessionId, SessionKind? SessionKind, Guid? GrantId, string Action, Guid NodeId);

    private static DecisionKey KeyOf(CurrentPrincipal p, string action, Guid nodeId) =>
        new(p.Type, p.PrincipalId, p.SessionId, p.SessionKind, p.GrantId, action, nodeId);

    /// <summary>
    /// The scope or reach filter again, over the path the ACEs were read with: a move between the two reads would otherwise pair the filter of the
    /// old path with the ACL of the new one.
    /// </summary>
    private static EvaluationInput FilterOver(AccessFactsReader.PrincipalShape shape, EvaluationInput input, IReadOnlyList<Guid> path, IReadOnlySet<Guid> roots) =>
        shape.IsScoped ? input with { InTokenScope = path.Any(roots.Contains) }
        : shape.IsDevice ? input with { InDeviceReach = path.Any(roots.Contains) }
        : input;

    public Task<AuthorizationDecision> AuthorizeAsync(CurrentPrincipal principal, string action, Guid nodeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!NodeActionCatalog.TryParse(action, out var flag))
            throw new ArgumentException($"'{action}' is not an action of the catalogue (ADR-0007).", nameof(action));

        return cache.GetOrAddAsync("decision", KeyOf(principal, action, nodeId),
            () => DecideAsync(principal, action, flag, nodeId, ct));
    }

    /// <summary>
    /// Every action the principal can take on the Node, in one pass of <see cref="AccessEvaluator.EvaluateAll"/> over the same facts and filters as
    /// <see cref="AuthorizeAsync"/> (issue 0086). An unknown Node gives an empty set. An admin acting through an assignment leaves one
    /// <c>authorization.admin.access</c> entry, with action <c>read</c>.
    /// </summary>
    public async Task<IReadOnlySet<string>> GetEffectiveActionsAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return new HashSet<string>();

        var shape = AccessFactsReader.ShapeOf(principal, location);
        var input = shape.Input;
        var reachable = true;
        HashSet<Guid> filterRoots = [];
        if (shape.IsScoped)
        {
            var scope = principal.Scope;
            var scopeActions = scope is { ScopeNodeIds.Count: > 0 } ? ParseKnown(scope.ScopeActions) : NodeActions.None;
            filterRoots = scope?.ScopeNodeIds.ToHashSet() ?? [];
            reachable = scopeActions != NodeActions.None && await storage.IsInSubtreeAsync(nodeId, filterRoots.ToArray(), ct);
            input = input with { TokenScopeActions = scopeActions, InTokenScope = reachable };
        }
        else if (shape.IsDevice)
        {
            var roots = (await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct)).ToHashSet();
            foreach (var contributor in reachContributors)
                roots.UnionWith(await contributor.GetReachRootsAsync(principal.PrincipalId, ct));
            filterRoots = roots;
            reachable = roots.Count > 0 && await storage.IsInSubtreeAsync(nodeId, roots.ToArray(), ct);
            input = input with { InDeviceReach = reachable };
        }

        // Outside the Token or grant scope or the Device reach the filters already answer every action: no ACL fact is worth reading.
        if (!reachable)
            return Allowed(AccessEvaluator.EvaluateAll(input));

        var pwa = await facts.ReadPwaFactsAsync(shape with { Input = input }, location, nodeId, useCache: true, ct);
        var results = AccessEvaluator.EvaluateAll(FilterOver(shape, pwa.Input, pwa.Ancestors, filterRoots));
        if (results.Values.Any(r => r is EvaluationResult.Allowed { Basis: AccessBasis.AdminAssignment }))
            await AuditAdminAccessAsync(principal, DeviceCloud.Authorization.Contracts.NodeActions.Read, nodeId, location.SpaceId, pwa.AssignedToOwner ? location.OwnerUserId : null, ct);
        return Allowed(results);
    }

    /// <summary>
    /// <see cref="AuthorizeAsync"/> for many Nodes (issue 0094, Q56): the same filters and the same evaluator, but the locations, the paths and the
    /// ACL slice are read once for the whole batch instead of once per Node. The decisions are left in the per-request cache.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, AuthorizationDecision>> AuthorizeManyAsync(
        CurrentPrincipal principal, string action, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(nodeIds);
        if (!NodeActionCatalog.TryParse(action, out var flag))
            throw new ArgumentException($"'{action}' is not an action of the catalogue (ADR-0007).", nameof(action));

        var result = new Dictionary<Guid, AuthorizationDecision>();
        var ids = nodeIds.Distinct().ToList();
        if (ids.Count == 0)
            return result;

        var locations = await storage.GetNodeLocationsManyAsync(ids, ct);
        var known = new List<Guid>();
        foreach (var id in ids)
            if (locations.ContainsKey(id)) known.Add(id);
            else result[id] = new AuthorizationDecision.Denied(DenialReason.NodeNotFound);

        var sensitiveOutsidePwa = NodeActionCatalog.IsSensitive(flag);
        var first = known.Count > 0 ? AccessFactsReader.ShapeOf(principal, locations[known[0]], flag) : null;
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> paths = new Dictionary<Guid, IReadOnlyList<Guid>>();
        HashSet<Guid> tokenRoots = [], deviceRoots = [];
        var scopeActions = NodeActions.None;
        if (first is { IsScoped: true } && !sensitiveOutsidePwa)
        {
            var scope = principal.Scope;
            scopeActions = scope is { ScopeNodeIds.Count: > 0 } ? ParseKnown(scope.ScopeActions) : NodeActions.None;
            if ((scopeActions & flag) != 0)
            {
                tokenRoots = scope!.ScopeNodeIds.ToHashSet();
                paths = await storage.GetAncestorIdsManyAsync(known, ct);
            }
        }
        else if (first is { IsDevice: true } && !sensitiveOutsidePwa)
        {
            deviceRoots = (await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct)).ToHashSet();
            foreach (var contributor in reachContributors)
                deviceRoots.UnionWith(await contributor.GetReachRootsAsync(principal.PrincipalId, ct));
            if (deviceRoots.Count > 0)
                paths = await storage.GetAncestorIdsManyAsync(known, ct);
        }

        var needFacts = new List<(Guid NodeId, AccessFactsReader.PrincipalShape Shape, NodeLocation Location)>();
        foreach (var id in known)
        {
            var location = locations[id];
            var shape = AccessFactsReader.ShapeOf(principal, location, flag);
            var input = shape.Input;
            if ((shape.IsToken || shape.Session != AccessSessionKind.Pwa) && sensitiveOutsidePwa)
            {
                result[id] = await MapAsync(AccessEvaluator.Evaluate(input), location, id, action, principal, null, ct);
                continue;
            }

            if (shape.IsScoped)
                input = input with
                {
                    TokenScopeActions = scopeActions,
                    InTokenScope = (scopeActions & flag) != 0 && paths.TryGetValue(id, out var p) && p.Any(tokenRoots.Contains),
                };
            else if (shape.IsDevice)
                input = input with { InDeviceReach = deviceRoots.Count > 0 && paths.TryGetValue(id, out var p) && p.Any(deviceRoots.Contains) };

            var early = AccessEvaluator.Evaluate(input);
            if (early is EvaluationResult.Allowed
                || early is EvaluationResult.Denied { Reason: AccessDenialReason.SensitiveActionNotAllowed or AccessDenialReason.OutOfTokenScope or AccessDenialReason.OutOfClientGrant
                    or AccessDenialReason.OutOfDeviceReach })
                result[id] = await MapAsync(early, location, id, action, principal, null, ct);
            else
                needFacts.Add((id, shape with { Input = input }, location));
        }

        var read = await facts.ReadPwaFactsManyAsync(needFacts, paths, ct);
        foreach (var (id, _, location) in needFacts)
        {
            var pwa = read[id];
            var shape = AccessFactsReader.ShapeOf(principal, location, flag);
            var evaluation = AccessEvaluator.Evaluate(FilterOver(shape, pwa.Input, pwa.Ancestors, shape.IsScoped ? tokenRoots : deviceRoots));
            result[id] = await MapAsync(evaluation, location, id, action, principal, pwa.AssignedToOwner ? location.OwnerUserId : null, ct);
        }

        foreach (var (id, decision) in result)
            await cache.GetOrAddAsync("decision", KeyOf(principal, action, id), () => Task.FromResult(decision));
        return result;
    }

    private static IReadOnlySet<string> Allowed(IReadOnlyDictionary<NodeActions, EvaluationResult> results) =>
        NodeActionCatalog.NamesOf(NodeActionCatalog.Singles.Where(a => results[a] is EvaluationResult.Allowed).Aggregate(NodeActions.None, (m, a) => m | a)).ToHashSet();

    private async Task<AuthorizationDecision> DecideAsync(CurrentPrincipal principal, string action, NodeActions flag, Guid nodeId, CancellationToken ct)
    {
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return new AuthorizationDecision.Denied(DenialReason.NodeNotFound);

        var shape = AccessFactsReader.ShapeOf(principal, location, flag);
        var (isToken, isDevice, session) = (shape.IsToken, shape.IsDevice, shape.Session);
        var input = shape.Input;
        HashSet<Guid> filterRoots = [];

        // The sensitive actions never reach a Token, an OAuth client or a Device: no fact is worth reading.
        if ((isToken || session != AccessSessionKind.Pwa) && NodeActionCatalog.IsSensitive(flag))
            return await MapAsync(AccessEvaluator.Evaluate(input), location, nodeId, action, principal, null, ct);

        if (shape.IsScoped)
        {
            var scope = principal.Scope;
            var scopeActions = scope is { ScopeNodeIds.Count: > 0 } ? ParseKnown(scope.ScopeActions) : NodeActions.None;
            filterRoots = scope?.ScopeNodeIds.ToHashSet() ?? [];
            input = input with
            {
                TokenScopeActions = scopeActions,
                InTokenScope = (scopeActions & flag) != 0 && await storage.IsInSubtreeAsync(nodeId, filterRoots.ToArray(), ct),
            };
        }
        else if (isDevice)
        {
            // Reach = DeviceRoots of the Device united with the roots of every contributor (authorization.md 3.3, 5.1 step 3).
            var roots = (await storage.ListDeviceRootIdsAsync(principal.PrincipalId, ct)).ToHashSet();
            foreach (var contributor in reachContributors)
                roots.UnionWith(await contributor.GetReachRootsAsync(principal.PrincipalId, ct));
            filterRoots = roots;
            input = input with { InDeviceReach = roots.Count > 0 && await storage.IsInSubtreeAsync(nodeId, roots.ToArray(), ct) };
        }

        // Without ACL facts the evaluator already answers the filters, the superadmin and the owner; only an ACL denial needs more.
        var early = AccessEvaluator.Evaluate(input);
        if (early is EvaluationResult.Allowed
            || early is EvaluationResult.Denied { Reason: AccessDenialReason.SensitiveActionNotAllowed or AccessDenialReason.OutOfTokenScope or AccessDenialReason.OutOfClientGrant
                or AccessDenialReason.OutOfDeviceReach })
            return await MapAsync(early, location, nodeId, action, principal, null, ct);

        var pwa = await facts.ReadPwaFactsAsync(shape with { Input = input }, location, nodeId, useCache: true, ct);
        // The assignment and the groups are read only for a user of the PWA; the evaluator ignores them for any other principal.
        var evaluation = AccessEvaluator.Evaluate(FilterOver(shape, pwa.Input, pwa.Ancestors, filterRoots));
        return await MapAsync(evaluation, location, nodeId, action, principal, pwa.AssignedToOwner ? location.OwnerUserId : null, ct);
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
                    AccessDenialReason.OutOfClientGrant => DenialReason.OutOfClientGrant,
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
