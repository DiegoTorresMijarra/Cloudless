using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using NodeActionCatalog = DeviceCloud.Authorization.Domain.NodeActionCatalog;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Authorization.Application.Acl;

/// <summary>
/// Use cases of the ACL of a Node with limited share (issue 0084, authorization.md 7.1 and 7.7). The permission is checked first, then the state of the
/// Node and of its Space, then the principal and the limited share; the checks are repeated inside the SERIALIZABLE transaction after the locks.
/// </summary>
public sealed class AclService(
    IStorageQueries storage,
    IIdentityQueries identity,
    INodeAclRepository acls,
    IGroupRepository groups,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationSettings settings,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    IAuthorizationEventPublisher events,
    TimeProvider time)
{
    private const string OpGet = "get_acl";
    private const string OpSet = "set_ace";
    private const string OpRemove = "remove_ace";

    private sealed record Failure(string Code, IReadOnlyList<string>? Excess = null);

    private sealed class FailureException(Failure failure) : Exception(failure.Code)
    {
        public Failure Failure { get; } = failure;
    }

    /// <summary>The facts of one evaluation: where the Node is, who asks and what they can do on it.</summary>
    private sealed record Facts(
        NodeLocation Location, EvaluationInput Input, IReadOnlyDictionary<NodeActions, EvaluationResult> Results, IReadOnlyList<Guid> Ancestors, AclSlice Slice)
    {
        public bool Can(NodeActions action) => Results[action] is EvaluationResult.Allowed;

        public NodeActions Effective => NodeActionCatalog.Singles.Where(Can).Aggregate(NodeActions.None, (m, a) => m | a);

        public bool BySuperadmin => Results[NodeActions.Share] is EvaluationResult.Allowed { Basis: AccessBasis.Superadmin }
            || Results[NodeActions.Admin] is EvaluationResult.Allowed { Basis: AccessBasis.Superadmin };
    }

    private sealed record Change(long Version, bool Created, Ace? Before, Ace? After, Facts Facts);

    // ---- templates ----

    public IReadOnlyList<AclTemplateView> ListAclTemplates(CurrentPrincipal actor) =>
    [
        new("reader", NodeActionCatalog.NamesOf(AclTemplates.Reader)),
        new("editor", NodeActionCatalog.NamesOf(AclTemplates.Editor)),
        new("manager", NodeActionCatalog.NamesOf(AclTemplates.Manager)),
    ];

    // ---- read ----

    public async Task<AclResult<NodeAclView>> GetNodeAclAsync(CurrentPrincipal actor, Guid nodeId, CancellationToken ct)
    {
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return AclResult<NodeAclView>.Fail(AclErrors.NodeNotFound);

        var facts = await ReadFactsAsync(actor, location, nodeId, ct);
        if (!facts.Can(NodeActions.Share) && !facts.Can(NodeActions.Admin))
            return await DeniedAsync<NodeAclView>(actor, OpGet, nodeId, null, location.SpaceId, new Failure(AclErrors.NodeActionDenied), ct);

        var view = await BuildViewAsync(facts, nodeId, ct);
        await AuditSuperadminAsync(actor, facts, OpGet, nodeId, null, ct);
        return AclResult<NodeAclView>.Ok(view);
    }

    private async Task<NodeAclView> BuildViewAsync(Facts facts, Guid nodeId, CancellationToken ct)
    {
        var names = new Dictionary<AcePrincipal, string?>();
        var own = await acls.GetAsync(nodeId, ct);
        var inherited = new List<InheritedAclView>();
        Guid? stopsAt = null;
        var ownCut = own?.InheritanceCut ?? false;

        if (ownCut)
        {
            stopsAt = nodeId;
        }
        else
        {
            var ancestors = facts.Ancestors;
            for (var i = 1; i < ancestors.Count; i++)
            {
                var ancestor = await acls.GetAsync(ancestors[i], ct);
                if (ancestor is null)
                    continue;
                if (ancestor.Aces.Count > 0)
                {
                    var readable = CanRead(facts, i);
                    var entries = await EntriesAsync(ancestor, names, ct);
                    inherited.Add(new InheritedAclView(readable ? ancestor.NodeId : null, readable ? await NameOfAsync(ancestor.NodeId, ct) : null, entries));
                }

                if (ancestor.InheritanceCut)
                {
                    stopsAt = CanRead(facts, i) ? ancestor.NodeId : null;
                    break;
                }
            }
        }

        var entriesOfNode = own is null ? [] : await EntriesAsync(own, names, ct);
        return new NodeAclView(nodeId, own?.Version ?? 0, ownCut, entriesOfNode, inherited, stopsAt);
    }

    /// <summary>authorization.md 7.7: an ancestor is readable when the actor could <c>read</c> it, which is decided over the path from it upwards.</summary>
    private static bool CanRead(Facts facts, int ancestorIndex)
    {
        var ids = facts.Ancestors.Skip(ancestorIndex).ToHashSet();
        var path = facts.Slice.Nodes.Where(n => ids.Contains(n.NodeId)).ToArray();
        return AccessEvaluator.Evaluate(facts.Input with { Action = NodeActions.Read, Path = path }) is EvaluationResult.Allowed;
    }

    private async Task<string?> NameOfAsync(Guid nodeId, CancellationToken ct) =>
        (await storage.GetNodeNamesAsync([nodeId], ct)).GetValueOrDefault(nodeId);

    private async Task<IReadOnlyList<AclEntryView>> EntriesAsync(NodeAcl acl, Dictionary<AcePrincipal, string?> names, CancellationToken ct)
    {
        var result = new List<AclEntryView>();
        foreach (var ace in acl.Aces.OrderBy(a => a.Principal.Type).ThenBy(a => a.Principal.Id))
        {
            if (!names.TryGetValue(ace.Principal, out var name))
            {
                name = ace.Principal.Type == AcePrincipalType.User
                    ? (await identity.GetUserSummaryAsync(ace.Principal.Id, ct))?.UserName
                    : (await groups.GetAsync(ace.Principal.Id, ct))?.Name;
                names[ace.Principal] = name;
            }

            result.Add(new AclEntryView(TypeName(ace.Principal.Type), ace.Principal.Id, name, NodeActionCatalog.NamesOf(ace.Allow), NodeActionCatalog.NamesOf(ace.Deny)));
        }

        return result;
    }

    // ---- write ----

    public async Task<AclResult<AceChangeView>> SetAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId,
        IReadOnlyList<string> allow, IReadOnlyList<string> deny, CancellationToken ct)
    {
        AcePrincipal principal;
        Ace ace;
        try
        {
            principal = ParsePrincipal(principalType, principalId);
            ace = Ace.Create(principal, NodeActionCatalog.ParseMany(allow), NodeActionCatalog.ParseMany(deny));
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<AceChangeView>.Fail(e.Code);
        }

        return await MutateAsync(actor, nodeId, principal, ace, OpSet, ct);
    }

    public async Task<AclResult<AceChangeView>> RemoveAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId, CancellationToken ct)
    {
        AcePrincipal principal;
        try
        {
            principal = ParsePrincipal(principalType, principalId);
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<AceChangeView>.Fail(e.Code);
        }

        return await MutateAsync(actor, nodeId, principal, null, OpRemove, ct);
    }

    private async Task<AclResult<AceChangeView>> MutateAsync(CurrentPrincipal actor, Guid nodeId, AcePrincipal principal, Ace? newAce, string operation, CancellationToken ct)
    {
        // First pass without locks: whoever may not change the ACL never takes one.
        var existing = (await acls.GetAsync(nodeId, ct))?.Aces.FirstOrDefault(a => a.Principal == principal);
        var (failure, facts) = await CheckAsync(actor, nodeId, principal, newAce, existing, ct);
        if (failure is not null)
            return await FailedAsync(actor, operation, nodeId, principal.Id, facts?.Location.SpaceId, failure, ct);

        Change change;
        try
        {
            change = await unitOfWork.ExecuteAsync(async token =>
            {
                // The group is locked FOR KEY SHARE before the ACL so a concurrent delete of the group cannot leave an ACE without principal.
                if (principal.Type == AcePrincipalType.Group && !await groups.LockForKeyShareAsync(principal.Id, token))
                    throw new FailureException(new Failure(AclErrors.PrincipalNotFound));

                var acl = await acls.LockForUpdateAsync(nodeId, facts!.Location.SpaceId, token);
                var current = acl.Aces.FirstOrDefault(a => a.Principal == principal);
                var (inner, fresh) = await CheckAsync(actor, nodeId, principal, newAce, current, token);
                if (inner is not null)
                    throw new FailureException(inner);

                if (newAce is null)
                    acl.RemoveAce(principal);
                else
                    acl.PutAce(newAce, settings.Current.MaxAcesPerNode);
                acl.Stamp(actor.UserId, time.GetUtcNow());
                await acls.SaveAsync(acl, token);
                return new Change(acl.Version, current is null, current, newAce, fresh!);
            }, ct);
        }
        catch (FailureException e)
        {
            return await FailedAsync(actor, operation, nodeId, principal.Id, facts!.Location.SpaceId, e.Failure, ct);
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<AceChangeView>.Fail(e.Code);
        }

        cache.Clear();
        var removed = newAce is null;
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), removed ? AuthorizationAuditActions.AceRemoved : AuthorizationAuditActions.AceSet,
            AuditOutcome.Succeeded, nodeId, principal.Id, new Dictionary<string, string>
            {
                ["spaceId"] = change.Facts.Location.SpaceId.ToString(),
                ["principalType"] = TypeName(principal.Type),
                ["allowBefore"] = Join(change.Before?.Allow),
                ["denyBefore"] = Join(change.Before?.Deny),
                ["allowAfter"] = Join(change.After?.Allow),
                ["denyAfter"] = Join(change.After?.Deny),
            }, null), ct);
        await AuditSuperadminAsync(actor, change.Facts, operation, nodeId, principal.Id, ct);
        await events.PublishAsync(new AceChanged(nodeId, change.Facts.Location.SpaceId, TypeName(principal.Type), principal.Id, removed), ct);
        return AclResult<AceChangeView>.Ok(new AceChangeView(change.Version, change.Created && !removed));
    }

    /// <summary>The ordered checks of a change; reads every fact again, so it serves both the pass before the locks and the one inside the transaction.</summary>
    private async Task<(Failure? Failure, Facts? Facts)> CheckAsync(CurrentPrincipal actor, Guid nodeId, AcePrincipal principal, Ace? newAce, Ace? existing, CancellationToken ct)
    {
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return (new Failure(AclErrors.NodeNotFound), null);

        var facts = await ReadFactsAsync(actor, location, nodeId, ct);
        if (!facts.Can(NodeActions.Share))
            return (new Failure(AclErrors.NodeActionDenied), facts);

        if (location.State == StorageNodeState.Trashed)
            return (new Failure(AclErrors.NodeInTrash), facts);
        if (await storage.GetSpaceSummaryAsync(location.SpaceId, ct) is { State: StorageSpaceState.Deleting })
            return (new Failure(AclErrors.SpaceDeleting), facts);

        if (principal.Type == AcePrincipalType.User)
        {
            var user = await identity.GetUserSummaryAsync(principal.Id, ct);
            if (user is null)
                return (new Failure(AclErrors.PrincipalNotFound), facts);
            if (user.Status != IdentityUserStatus.Active)
                return (new Failure(AclErrors.PrincipalNotActive), facts);
        }
        else if (await groups.GetAsync(principal.Id, ct) is null)
        {
            return (new Failure(AclErrors.PrincipalNotFound), facts);
        }

        // Q60: the owner of a Space may handle the ACEs of the groups they belong to, in their own Space; nobody else may touch their own access.
        var affectsSelf = principal.Type == AcePrincipalType.User
            ? principal.Id == actor.UserId
            : facts.Input.GroupIds.Contains(principal.Id) && actor.UserId != location.OwnerUserId;
        if (affectsSelf)
            return (new Failure(AclErrors.AceAffectsSelf), facts);

        var requested = (newAce?.Allow ?? NodeActions.None) | (newAce?.Deny ?? NodeActions.None)
            | (existing?.Allow ?? NodeActions.None) | (existing?.Deny ?? NodeActions.None);
        var excess = requested & ~facts.Effective;
        if (excess != NodeActions.None)
            return (new Failure(AclErrors.ShareExceedsOwnPermissions, NodeActionCatalog.NamesOf(excess)), facts);

        return (null, facts);
    }

    // ---- facts ----

    private async Task<Facts> ReadFactsAsync(CurrentPrincipal actor, NodeLocation location, Guid nodeId, CancellationToken ct)
    {
        var isToken = actor.Type == PrincipalType.Token;
        var isDevice = actor.Type == PrincipalType.Device || actor.SessionKind == SessionKind.Device;
        var session = isDevice ? AccessSessionKind.Device
            : actor.SessionKind == SessionKind.OAuthClient ? AccessSessionKind.OAuthClient
            : AccessSessionKind.Pwa;
        var role = (AccessRole)(int)actor.Role;
        var input = new EvaluationInput
        {
            Principal = isToken ? PrincipalKind.Token : PrincipalKind.User,
            Session = session,
            UserId = actor.UserId,
            Role = role,
            OwnerUserId = location.OwnerUserId,
        };

        // A Token, an OAuth client or a Device never holds the sensitive actions (share, admin): the evaluator denies them without more facts.
        var restricted = isToken || session != AccessSessionKind.Pwa;
        if (restricted)
            return new Facts(location, input, AccessEvaluator.EvaluateAll(input), [nodeId], new AclSlice([]));

        var assignedToSpace = false;
        var assignedToOwner = false;
        if (role == AccessRole.Admin)
        {
            assignedToSpace = await assignments.ExistsAsync(actor.UserId, AssignmentTarget.Space(location.SpaceId), ct);
            if (!assignedToSpace)
                assignedToOwner = await identity.GetUserSummaryAsync(location.OwnerUserId, ct) is { Role: GlobalRole.User }
                    && await assignments.ExistsAsync(actor.UserId, AssignmentTarget.User(location.OwnerUserId), ct);
        }

        var (groupIds, slice, ancestors) = await ReadConsistentAsync(actor.UserId, nodeId, ct);
        input = input with { AssignedToSpace = assignedToSpace, AssignedToOwner = assignedToOwner, GroupIds = groupIds, Path = slice.Nodes };
        return new Facts(location, input, AccessEvaluator.EvaluateAll(input), ancestors, slice);
    }

    /// <summary>authorization.md 5.4: the path is read before and after the snapshot; if a move changed it, the read is repeated.</summary>
    private async Task<(IReadOnlySet<Guid> Groups, AclSlice Slice, IReadOnlyList<Guid> Ancestors)> ReadConsistentAsync(Guid userId, Guid nodeId, CancellationToken ct)
    {
        var attempts = Math.Max(1, settings.Current.AncestorRecheckAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var before = await storage.GetAncestorIdsAsync(nodeId, ct);
            var (groupIds, slice) = await unitOfWork.ReadSnapshotAsync(async token =>
            {
                var ids = await groups.ListGroupIdsOfUserAsync(userId, token);
                return (ids, await acls.GetSliceAsync(before, userId, ids, token));
            }, ct);
            var after = await storage.GetAncestorIdsAsync(nodeId, ct);
            if (before.SequenceEqual(after))
                return (groupIds.ToHashSet(), slice, before);
        }

        throw new AuthorizationBusyException($"The path of Node {nodeId} kept changing during {attempts} reads.");
    }

    // ---- audit and results ----

    private async Task<AclResult<AceChangeView>> FailedAsync(CurrentPrincipal actor, string operation, Guid nodeId, Guid? targetId, Guid? spaceId, Failure failure, CancellationToken ct) =>
        await DeniedAsync<AceChangeView>(actor, operation, nodeId, targetId, spaceId, failure, ct);

    /// <summary>The 403 codes are audited as <c>authorization.access.denied</c>; the other errors are plain validation results.</summary>
    private async Task<AclResult<T>> DeniedAsync<T>(CurrentPrincipal actor, string operation, Guid nodeId, Guid? targetId, Guid? spaceId, Failure failure, CancellationToken ct)
    {
        if (failure.Code is AclErrors.NodeActionDenied or AclErrors.ShareExceedsOwnPermissions or AclErrors.AceAffectsSelf)
        {
            var details = new Dictionary<string, string> { ["operation"] = operation, ["reason"] = failure.Code };
            if (spaceId is { } space)
                details["spaceId"] = space.ToString();
            if (failure.Excess is { Count: > 0 } excess)
                details["actions"] = string.Join(',', excess);
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), AuthorizationAuditActions.AccessDenied, AuditOutcome.Denied,
                nodeId, targetId, details, null), ct);
        }

        return AclResult<T>.Fail(failure.Code, failure.Excess);
    }

    /// <summary>The superadmin acting in a Space that is not theirs leaves a trace (authorization.md 8.2).</summary>
    private Task AuditSuperadminAsync(CurrentPrincipal actor, Facts facts, string operation, Guid nodeId, Guid? targetId, CancellationToken ct) =>
        facts.BySuperadmin && facts.Location.OwnerUserId != actor.UserId
            ? audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), AuthorizationAuditActions.SuperadminAccess, AuditOutcome.Succeeded, nodeId, targetId,
                new Dictionary<string, string> { ["operation"] = operation, ["spaceId"] = facts.Location.SpaceId.ToString() }, null), ct)
            : Task.CompletedTask;

    // ---- helpers ----

    private static AcePrincipal ParsePrincipal(string type, Guid id) => type switch
    {
        "user" => AcePrincipal.User(id),
        "group" => AcePrincipal.Group(id),
        _ => throw new AuthorizationDomainException(AclErrors.InvalidPrincipalType),
    };

    private static string TypeName(AcePrincipalType type) => type == AcePrincipalType.User ? "user" : "group";

    private static string Join(NodeActions? mask) => string.Join(',', NodeActionCatalog.NamesOf(mask ?? NodeActions.None));

    private static AuditPrincipal PrincipalOf(CurrentPrincipal actor) => actor.Type switch
    {
        PrincipalType.Device => AuditPrincipal.Device(actor.PrincipalId, actor.UserId),
        PrincipalType.Token => AuditPrincipal.Token(actor.PrincipalId, actor.UserId),
        _ => AuditPrincipal.User(actor.UserId),
    };
}
