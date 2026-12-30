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
    TimeProvider time,
    IAuthorizationQueries queries,
    IAclMutationHook? mutationHook = null,
    AclMutationLimiter? limiter = null)
{
    private readonly IAclMutationHook hook = mutationHook ?? new NoAclMutationHook();

    private readonly AccessFactsReader reader = new(storage, identity, acls, groups, assignments, unitOfWork, settings, cache);

    private const string OpGet = "get_acl";
    private const string OpSet = "set_ace";
    private const string OpRemove = "remove_ace";
    private const string OpInheritance = "set_inheritance";
    private const string OpExplain = "explain_permissions";

    private sealed record Failure(string Code, IReadOnlyList<string>? Excess = null);

    /// <summary>The path or the owner of the Node changed between the check and the commit (5.4): the transaction is rolled back and the change repeated.</summary>
    private sealed class PathChangedException : Exception;

    private sealed class FailureException(Failure failure) : Exception(failure.Code)
    {
        public Failure Failure { get; } = failure;
    }

    /// <summary>The facts of one evaluation: where the Node is, who asks and what they can do on it.</summary>
    private sealed record Facts(
        NodeLocation Location, EvaluationInput Input, IReadOnlyDictionary<NodeActions, EvaluationResult> Results, IReadOnlyList<Guid> Ancestors, AclSlice Slice,
        bool AssignedToOwner, bool OwnerIsUser = false)
    {
        /// <summary>What was read before the transaction, handed back so the transaction does not call Storage or Identity (authorization.md 7.10).</summary>
        public AccessFactsReader.PathHint Hint => new(Ancestors, OwnerIsUser);

        public bool Can(NodeActions action) => Results[action] is EvaluationResult.Allowed;

        public NodeActions Effective => NodeActionCatalog.Singles.Where(Can).Aggregate(NodeActions.None, (m, a) => m | a);

        /// <summary>The permission that opens the ACL (<c>share</c>, or <c>admin</c> for a read) when it comes from an admin assignment.</summary>
        public string? AdminAssignmentAction =>
            Results[NodeActions.Share] is EvaluationResult.Allowed { Basis: AccessBasis.AdminAssignment } ? DeviceCloud.Authorization.Contracts.NodeActions.Share
            : !Can(NodeActions.Share) && Results[NodeActions.Admin] is EvaluationResult.Allowed { Basis: AccessBasis.AdminAssignment } ? DeviceCloud.Authorization.Contracts.NodeActions.Admin
            : null;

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
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<NodeAclView>.Fail(refused);
        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return AclResult<NodeAclView>.Fail(AclErrors.NodeNotFound);

        var facts = await ReadFactsAsync(actor, location, nodeId, ct);
        if (!facts.Can(NodeActions.Share) && !facts.Can(NodeActions.Admin))
            return await DeniedAsync<NodeAclView>(actor, OpGet, nodeId, null, location.SpaceId, new Failure(AclErrors.NodeActionDenied), ct);

        await AuditAdminAccessAsync(actor, facts, nodeId, ct);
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

    private Task<IReadOnlyList<AclEntryView>> EntriesAsync(NodeAcl acl, Dictionary<AcePrincipal, string?> names, CancellationToken ct) =>
        EntriesOfAsync(acl.Aces, names, ct);

    private async Task<IReadOnlyList<AclEntryView>> EntriesOfAsync(IEnumerable<Ace> aces, Dictionary<AcePrincipal, string?> names, CancellationToken ct)
    {
        var result = new List<AclEntryView>();
        foreach (var ace in aces.OrderBy(a => a.Principal.Type).ThenBy(a => a.Principal.Id))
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

    // ---- explain (0086) ----

    /// <summary>
    /// authorization.md 7.7: why a principal can or cannot do each action on a Node. The permission (<c>share</c> or <c>admin</c>) is checked after the
    /// Node and before the principal, so a refused actor learns nothing about who exists. The facts are the evaluator's own (no third copy).
    /// </summary>
    public async Task<AclResult<PermissionExplanationView>> ExplainPermissionsAsync(
        CurrentPrincipal actor, Guid nodeId, string? principalType, Guid? principalId, CancellationToken ct)
    {
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<PermissionExplanationView>.Fail(refused);
        var self = principalType is null && principalId is null;
        if (!self && (principalType is not ("user" or "group") || principalId is null))
            return AclResult<PermissionExplanationView>.Fail(AclErrors.InvalidPrincipalType);

        var location = await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return AclResult<PermissionExplanationView>.Fail(AclErrors.NodeNotFound);

        var actorFacts = await ReadFactsAsync(actor, location, nodeId, ct);
        if (!actorFacts.Can(NodeActions.Share) && !actorFacts.Can(NodeActions.Admin))
            return await DeniedAsync<PermissionExplanationView>(actor, OpExplain, nodeId, null, location.SpaceId, new Failure(AclErrors.NodeActionDenied), ct);

        ExplainedPrincipalView target;
        IReadOnlyDictionary<NodeActions, EvaluationResult> results;
        if (self)
        {
            target = new ExplainedPrincipalView("user", actor.UserId, (await identity.GetUserSummaryAsync(actor.UserId, ct))?.UserName);
            results = actorFacts.Results;
        }
        else if (principalType == "user")
        {
            var user = await identity.GetUserSummaryAsync(principalId!.Value, ct);
            if (user is null)
                return AclResult<PermissionExplanationView>.Fail(AclErrors.PrincipalNotFound);
            var asUser = new CurrentPrincipal(PrincipalType.User, user.Id, user.Id, user.Role, null, null, SessionKind.Pwa);
            var shape = AccessFactsReader.ShapeOf(asUser, location);
            var pwa = await reader.ReadPwaFactsAsync(shape, location, nodeId, useCache: false, ct);
            target = new ExplainedPrincipalView("user", user.Id, user.UserName);
            results = AccessEvaluator.EvaluateAll(pwa.Input);
        }
        else
        {
            var group = await groups.GetAsync(principalId!.Value, ct);
            if (group is null)
                return AclResult<PermissionExplanationView>.Fail(AclErrors.PrincipalNotFound);

            // A group is explained as a member with no individual ACE and no other group: only the ACEs of the group take part.
            var stand = Guid.NewGuid();
            var asMember = new CurrentPrincipal(PrincipalType.User, stand, stand, GlobalRole.User, null, null, SessionKind.Pwa);
            var shape = AccessFactsReader.ShapeOf(asMember, location);
            var pwa = await reader.ReadPwaFactsAsync(shape, location, nodeId, useCache: false, ct, onlyGroups: new HashSet<Guid> { group.Id });
            target = new ExplainedPrincipalView("group", group.Id, group.Name);
            results = AccessEvaluator.EvaluateAll(pwa.Input);
        }

        await AuditAdminAccessAsync(actor, actorFacts, nodeId, ct);
        var view = await BuildExplanationAsync(actorFacts, nodeId, target, results, ct);
        await AuditSuperadminAsync(actor, actorFacts, OpExplain, nodeId, principalId, ct);
        return AclResult<PermissionExplanationView>.Ok(view);
    }

    private async Task<PermissionExplanationView> BuildExplanationAsync(
        Facts actorFacts, Guid nodeId, ExplainedPrincipalView target, IReadOnlyDictionary<NodeActions, EvaluationResult> results, CancellationToken ct)
    {
        // One search decides every action, so the trace is the same whichever action it is read from.
        var reference = results[NodeActions.Read];
        var trace = reference.Trace;

        var basis = reference is EvaluationResult.Allowed { Basis: not AccessBasis.Acl } allowedBasis
            ? allowedBasis.Basis switch { AccessBasis.Owner => "owner", AccessBasis.Superadmin => "superadmin", _ => "admin_assignment" }
            : trace.DecidingNodeId is null ? "none" : "acl";

        // 7.7: whoever gets in through an ACL does not tell the superadmin from an assigned admin.
        var restricted = ActorBasisIsAcl(actorFacts);
        var privileged = restricted && basis is "superadmin" or "admin_assignment";
        if (privileged)
            basis = "privileged";

        Guid? Readable(Guid? id)
        {
            if (id is not { } value)
                return null;
            var index = actorFacts.Ancestors.ToList().IndexOf(value);
            return index >= 0 && (!restricted || CanRead(actorFacts, index)) ? value : null;
        }

        var entries = await EntriesOfAsync(trace.DecidingAces, new Dictionary<AcePrincipal, string?>(), ct);
        var actions = NodeActionCatalog.Singles.Select(a =>
        {
            var (allowed, reason) = results[a] switch
            {
                EvaluationResult.Allowed { Basis: AccessBasis.Owner } => (true, "owner"),
                EvaluationResult.Allowed { Basis: AccessBasis.Superadmin } => (true, privileged ? "privileged" : "superadmin"),
                EvaluationResult.Allowed { Basis: AccessBasis.AdminAssignment } => (true, privileged ? "privileged" : "admin_assignment"),
                EvaluationResult.Allowed => (true, "allowed_by_ace"),
                EvaluationResult.Denied { Reason: AccessDenialReason.DeniedByAce } => (false, "denied_by_ace"),
                EvaluationResult.Denied { Reason: AccessDenialReason.NotGrantedByAce } => (false, "not_granted_by_ace"),
                _ => (false, "no_ace"),
            };
            return new ExplainedActionView(NodeActionCatalog.NamesOf(a)[0], allowed, reason);
        }).ToList();

        var decidedBy = trace.DecidedBy switch { DecidedBy.Individual => "individual", DecidedBy.Groups => "groups", _ => null };
        return new PermissionExplanationView(nodeId, target, basis, trace.CutNodeId is not null, Readable(trace.CutNodeId), Readable(trace.DecidingNodeId), decidedBy, entries, actions);
    }

    /// <summary>True when the actor gets <c>share</c> or <c>admin</c> through an ACE, not as owner, superadmin or assigned admin.</summary>
    private static bool ActorBasisIsAcl(Facts actor) =>
        (actor.Can(NodeActions.Share) ? actor.Results[NodeActions.Share] : actor.Results[NodeActions.Admin]) is EvaluationResult.Allowed { Basis: AccessBasis.Acl };

    /// <summary>The effective actions of the actor on a Node (any principal; a Token and a Device keep their filters). It needs no permission.</summary>
    public async Task<AclResult<IReadOnlyList<string>>> GetMyPermissionsAsync(CurrentPrincipal actor, Guid nodeId, CancellationToken ct)
    {
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<IReadOnlyList<string>>.Fail(refused);
        if (await storage.GetNodeLocationAsync(nodeId, ct) is null)
            return AclResult<IReadOnlyList<string>>.Fail(AclErrors.NodeNotFound);

        var set = await queries.GetEffectiveActionsAsync(actor, nodeId, ct);
        return AclResult<IReadOnlyList<string>>.Ok(DeviceCloud.Authorization.Contracts.NodeActions.All.Where(set.Contains).ToList());
    }

    // ---- write ----

    public Task<AclResult<AceChangeView>> SetAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId,
        IReadOnlyList<string> allow, IReadOnlyList<string> deny, CancellationToken ct) =>
        SetAceAsync(actor, nodeId, principalType, principalId, allow, deny, null, ct);

    /// <param name="ifMatch">The version of the ACL the caller saw (the <c>If-Match</c>); null means unconditional.</param>
    public async Task<AclResult<AceChangeView>> SetAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId,
        IReadOnlyList<string> allow, IReadOnlyList<string> deny, long? ifMatch, CancellationToken ct)
    {
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<AceChangeView>.Fail(refused);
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

        return await MutateAsync(actor, nodeId, principal, ace, OpSet, ifMatch, ct);
    }

    public Task<AclResult<AceChangeView>> RemoveAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId, CancellationToken ct) =>
        RemoveAceAsync(actor, nodeId, principalType, principalId, null, ct);

    public async Task<AclResult<AceChangeView>> RemoveAceAsync(CurrentPrincipal actor, Guid nodeId, string principalType, Guid principalId, long? ifMatch, CancellationToken ct)
    {
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<AceChangeView>.Fail(refused);
        AcePrincipal principal;
        try
        {
            principal = ParsePrincipal(principalType, principalId);
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<AceChangeView>.Fail(e.Code);
        }

        return await MutateAsync(actor, nodeId, principal, null, OpRemove, ifMatch, ct);
    }

    /// <summary>
    /// Cuts (<paramref name="inherit"/> false) or restores the inheritance of a folder (authorization.md 7.3). Idempotent: when the Node is already in the
    /// requested state nothing is written, audited or published. Returns the version of the ACL. Restoring needs limited share (Q63).
    /// </summary>
    public Task<AclResult<long>> SetInheritanceAsync(CurrentPrincipal actor, Guid nodeId, bool inherit, CancellationToken ct) =>
        SetInheritanceAsync(actor, nodeId, inherit, null, ct);

    public async Task<AclResult<long>> SetInheritanceAsync(CurrentPrincipal actor, Guid nodeId, bool inherit, long? ifMatch, CancellationToken ct)
    {
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, AuthorizationAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<long>.Fail(refused);
        var first = await CheckInheritanceAsync(actor, nodeId, inherit, await acls.GetAsync(nodeId, ct), ct);
        if (first.Facts is not null && first.Facts.Can(NodeActions.Share))
            await AuditAdminAccessAsync(actor, first.Facts, nodeId, ct);
        if (first.Failure is not null)
            return await DeniedAsync<long>(actor, OpInheritance, nodeId, null, first.Facts?.Location.SpaceId, first.Failure, ct);

        var facts = first.Facts!;
        (long Version, bool Changed, Facts Facts)? change = null;
        try
        {
            using var slot = await Slot(ct);
            var attempts = Math.Max(1, settings.Current.AncestorRecheckAttempts);
            var prior = first;
            for (var attempt = 0; attempt < attempts && change is null; attempt++)
            {
                if (attempt > 0)
                {
                    // 7.1 step 4: a changed path repeats from step 2, outside the transaction.
                    prior = await CheckInheritanceAsync(actor, nodeId, inherit, await acls.GetAsync(nodeId, ct), ct);
                    if (prior.Failure is not null)
                        throw new FailureException(prior.Failure);
                }

                try
                {
                    change = await unitOfWork.ExecuteAsync<(long Version, bool Changed, Facts Facts)?>(async token =>
                    {
                        await hook.ReachedAsync(AclMutationPoint.InsideTransaction, nodeId, token);
                        var acl = await acls.LockForUpdateAsync(nodeId, prior.Facts!.Location.SpaceId, token);
                        var pathBefore = (prior.Facts.Ancestors, Owner: (Guid?)prior.Facts.Location.OwnerUserId);
                        var (inner, fresh, kind, isRoot) = await CheckInheritanceAsync(actor, nodeId, inherit, acl, token, prior);
                        if (inner is not null)
                            throw new FailureException(inner);
                        if (ifMatch is { } expected && expected != acl.Version)
                            throw new FailureException(new Failure(AclErrors.AclVersionMismatch));
                        if (acl.InheritanceCut == !inherit)
                            return (acl.Version, false, fresh!);

                        if (inherit)
                            acl.ClearInheritanceCut();
                        else
                            acl.SetInheritanceCut(kind, isRoot);
                        acl.Stamp(actor.UserId, time.GetUtcNow());
                        await acls.SaveAsync(acl, token);
                        await hook.ReachedAsync(AclMutationPoint.BeforeCommit, nodeId, token);
                        await EnsurePathUnchangedAsync(nodeId, pathBefore, token);
                        return (acl.Version, true, fresh!);
                    }, ct);
                }
                catch (PathChangedException)
                {
                }
            }

            if (change is null)
                throw new AuthorizationBusyException($"The path of Node {nodeId} kept changing during {attempts} attempts.");
        }
        catch (FailureException e)
        {
            return await DeniedAsync<long>(actor, OpInheritance, nodeId, null, facts.Location.SpaceId, e.Failure, ct);
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<long>.Fail(e.Code);
        }

        if (!change.Value.Changed)
            return AclResult<long>.Ok(change.Value.Version);

        cache.Clear();
        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor),
            inherit ? AuthorizationAuditActions.InheritanceRestored : AuthorizationAuditActions.InheritanceCut, AuditOutcome.Succeeded, nodeId, null,
            new Dictionary<string, string> { ["spaceId"] = change.Value.Facts.Location.SpaceId.ToString() }, null), ct);
        await AuditSuperadminAsync(actor, change.Value.Facts, OpInheritance, nodeId, null, ct);
        await events.PublishAsync(new InheritanceChanged(nodeId, change.Value.Facts.Location.SpaceId, !inherit), ct);
        return AclResult<long>.Ok(change.Value.Version);
    }

    /// <summary>The ordered checks of a change of the mark: permission, then trash and Space, then kind and root, then (restoring) limited share (Q63).</summary>
    private async Task<(Failure? Failure, Facts? Facts, AclNodeKind Kind, bool IsRoot)> CheckInheritanceAsync(
        CurrentPrincipal actor, Guid nodeId, bool inherit, NodeAcl? own, CancellationToken ct,
        (Failure? Failure, Facts? Facts, AclNodeKind Kind, bool IsRoot)? prior = null)
    {
        // With prior (inside the transaction) what came from Storage and Identity was read before it: no call to either module.
        var location = prior?.Facts!.Location ?? await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return (new Failure(AclErrors.NodeNotFound), null, default, false);

        var facts = await ReadFactsAsync(actor, location, nodeId, ct, prior?.Facts!.Hint);
        if (!facts.Can(NodeActions.Share))
            return (new Failure(AclErrors.NodeActionDenied), facts, default, false);

        AclNodeKind kind;
        bool isRoot;
        if (prior is { } known)
        {
            (kind, isRoot) = (known.Kind, known.IsRoot);
        }
        else
        {
            if (location.State == StorageNodeState.Trashed)
                return (new Failure(AclErrors.NodeInTrash), facts, default, false);
            var space = await storage.GetSpaceSummaryAsync(location.SpaceId, ct);
            if (space is { State: StorageSpaceState.Deleting })
                return (new Failure(AclErrors.SpaceDeleting), facts, default, false);

            kind = location.Kind switch
            {
                StorageNodeKind.File => AclNodeKind.File,
                StorageNodeKind.DeviceRoot => AclNodeKind.DeviceRoot,
                _ => AclNodeKind.Folder,
            };
            isRoot = space?.RootNodeId == nodeId;
        }

        if (kind == AclNodeKind.File)
            return (new Failure(AclErrors.NotAFolder), facts, kind, isRoot);
        if (isRoot)
            return (new Failure(AclErrors.InheritanceNotApplicable), facts, kind, isRoot);

        if (inherit && own is { InheritanceCut: true })
        {
            // Q63: what the restore exposes (every ACE of the ancestors up to the next cut, allow or deny) must be within what the actor can do here.
            var exposed = NodeActions.None;
            for (var i = 1; i < facts.Ancestors.Count; i++)
            {
                var ancestor = await acls.GetAsync(facts.Ancestors[i], ct);
                if (ancestor is null)
                    continue;
                exposed = ancestor.Aces.Aggregate(exposed, (m, a) => m | a.Allow | a.Deny);
                if (ancestor.InheritanceCut)
                    break;
            }

            var excess = exposed & ~facts.Effective;
            if (excess != NodeActions.None)
                return (new Failure(AclErrors.ShareExceedsOwnPermissions, NodeActionCatalog.NamesOf(excess)), facts, kind, isRoot);
        }

        return (null, facts, kind, isRoot);
    }

    private async Task<AclResult<AceChangeView>> MutateAsync(CurrentPrincipal actor, Guid nodeId, AcePrincipal principal, Ace? newAce, string operation, long? ifMatch, CancellationToken ct)
    {
        // First pass without locks: whoever may not change the ACL never takes one.
        var existing = (await acls.GetAsync(nodeId, ct))?.Aces.FirstOrDefault(a => a.Principal == principal);
        var (failure, facts) = await CheckAsync(actor, nodeId, principal, newAce, existing, ct);

        // The access is granted by the assignment as soon as the permission is there, whatever the later checks say (as AuthorizationService does).
        if (facts is not null && facts.Can(NodeActions.Share))
            await AuditAdminAccessAsync(actor, facts, nodeId, ct);
        if (failure is not null)
            return await FailedAsync(actor, operation, nodeId, principal.Id, facts?.Location.SpaceId, failure, ct);

        Change? result = null;
        try
        {
            using var slot = await Slot(ct);
            var attempts = Math.Max(1, settings.Current.AncestorRecheckAttempts);
            var prior = facts!;
            for (var attempt = 0; attempt < attempts && result is null; attempt++)
            {
                if (attempt > 0)
                {
                    // 7.1 step 4: a changed path repeats from step 2, outside the transaction.
                    var again = (await acls.GetAsync(nodeId, ct))?.Aces.FirstOrDefault(a => a.Principal == principal);
                    var (retryFailure, retryFacts) = await CheckAsync(actor, nodeId, principal, newAce, again, ct);
                    if (retryFailure is not null)
                        throw new FailureException(retryFailure);
                    prior = retryFacts!;
                }

                try
                {
                    result = await unitOfWork.ExecuteAsync<Change?>(async token =>
                    {
                        await hook.ReachedAsync(AclMutationPoint.InsideTransaction, nodeId, token);

                        // The group is locked FOR KEY SHARE before the ACL so a concurrent delete of the group cannot leave an ACE without principal.
                        if (principal.Type == AcePrincipalType.Group && !await groups.LockForKeyShareAsync(principal.Id, token))
                            throw new FailureException(new Failure(AclErrors.PrincipalNotFound));

                        var acl = await acls.LockForUpdateAsync(nodeId, prior.Location.SpaceId, token);
                        var pathBefore = (prior.Ancestors, Owner: (Guid?)prior.Location.OwnerUserId);
                        var current = acl.Aces.FirstOrDefault(a => a.Principal == principal);
                        var (inner, fresh) = await CheckAsync(actor, nodeId, principal, newAce, current, token, prior);
                        if (inner is not null)
                            throw new FailureException(inner);
                        // After the permission: whoever may not edit gets a 403 whatever the version says.
                        if (ifMatch is { } expected && expected != acl.Version)
                            throw new FailureException(new Failure(AclErrors.AclVersionMismatch));

                        if (newAce is null)
                            acl.RemoveAce(principal);
                        else
                            acl.PutAce(newAce, settings.Current.MaxAcesPerNode);
                        acl.Stamp(actor.UserId, time.GetUtcNow());
                        await acls.SaveAsync(acl, token);
                        await hook.ReachedAsync(AclMutationPoint.BeforeCommit, nodeId, token);
                        await EnsurePathUnchangedAsync(nodeId, pathBefore, token);
                        return new Change(acl.Version, current is null, current, newAce, fresh!);
                    }, ct);
                }
                catch (PathChangedException)
                {
                }
            }

            if (result is null)
                throw new AuthorizationBusyException($"The path of Node {nodeId} kept changing during {attempts} attempts.");
        }
        catch (FailureException e)
        {
            return await FailedAsync(actor, operation, nodeId, principal.Id, facts!.Location.SpaceId, e.Failure, ct);
        }
        catch (AuthorizationDomainException e)
        {
            return AclResult<AceChangeView>.Fail(e.Code);
        }

        var change = result;
        // Committed: a cancellation from here on would report as failed a change that is made, and lose its audit and event.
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
            }, null), CancellationToken.None);
        await AuditSuperadminAsync(actor, change.Facts, operation, nodeId, principal.Id, CancellationToken.None);
        await events.PublishAsync(new AceChanged(nodeId, change.Facts.Location.SpaceId, TypeName(principal.Type), principal.Id, removed), CancellationToken.None);
        return AclResult<AceChangeView>.Ok(new AceChangeView(change.Version, change.Created && !removed));
    }

    /// <summary>A slot of the in-process limiter (authorization.md 7.10), taken before the transaction opens and released when the mutation ends.</summary>
    private async Task<IDisposable> Slot(CancellationToken ct) => limiter is null ? NoSlot.Instance : await limiter.AcquireAsync(ct);

    private sealed class NoSlot : IDisposable
    {
        public static readonly NoSlot Instance = new();

        public void Dispose()
        {
        }
    }

    private async Task<(IReadOnlyList<Guid> Ancestors, Guid? Owner)> ReadPathAsync(Guid nodeId, CancellationToken ct)
    {
        var ancestors = await storage.GetAncestorIdsAsync(nodeId, ct);
        var owner = (await storage.GetNodeLocationAsync(nodeId, ct))?.OwnerUserId;
        return (ancestors, owner);
    }

    /// <summary>Double read just before the commit (5.4): if a move changed the path or the owner since the check, the transaction is abandoned.</summary>
    private async Task EnsurePathUnchangedAsync(Guid nodeId, (IReadOnlyList<Guid> Ancestors, Guid? Owner) before, CancellationToken ct)
    {
        var after = await ReadPathAsync(nodeId, ct);
        if (after.Owner != before.Owner || !after.Ancestors.SequenceEqual(before.Ancestors))
            throw new PathChangedException();
    }

    /// <summary>The ordered checks of a change; reads every fact again, so it serves both the pass before the locks and the one inside the transaction.</summary>
    private async Task<(Failure? Failure, Facts? Facts)> CheckAsync(CurrentPrincipal actor, Guid nodeId, AcePrincipal principal, Ace? newAce, Ace? existing, CancellationToken ct, Facts? prior = null)
    {
        // With prior (inside the transaction) the facts of Storage and Identity are the ones read before it: no call to either module.
        var location = prior?.Location ?? await storage.GetNodeLocationAsync(nodeId, ct);
        if (location is null)
            return (new Failure(AclErrors.NodeNotFound), null);

        var facts = await ReadFactsAsync(actor, location, nodeId, ct, prior?.Hint);
        if (!facts.Can(NodeActions.Share))
            return (new Failure(AclErrors.NodeActionDenied), facts);

        if (prior is null)
        {
            if (location.State == StorageNodeState.Trashed)
                return (new Failure(AclErrors.NodeInTrash), facts);
            if (await storage.GetSpaceSummaryAsync(location.SpaceId, ct) is { State: StorageSpaceState.Deleting })
                return (new Failure(AclErrors.SpaceDeleting), facts);
        }

        if (principal.Type == AcePrincipalType.User)
        {
            if (prior is null)
            {
                var user = await identity.GetUserSummaryAsync(principal.Id, ct);
                if (user is null)
                    return (new Failure(AclErrors.PrincipalNotFound), facts);
                if (user.Status != IdentityUserStatus.Active)
                    return (new Failure(AclErrors.PrincipalNotActive), facts);
            }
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

    private async Task<Facts> ReadFactsAsync(CurrentPrincipal actor, NodeLocation location, Guid nodeId, CancellationToken ct, AccessFactsReader.PathHint? fixedPath = null)
    {
        var shape = AccessFactsReader.ShapeOf(actor, location);

        // A Token, an OAuth client or a Device never holds the sensitive actions (share, admin): the evaluator denies them without more facts.
        if (!shape.PwaUser)
            return new Facts(location, shape.Input, AccessEvaluator.EvaluateAll(shape.Input), [nodeId], new AclSlice([]), false);

        // Never cached: the checks are repeated inside the transaction and must see the current groups and assignments.
        // The role of the owner is read here, before the transaction, so the transaction can repeat the check without calling Identity.
        var ownerIsUser = fixedPath?.OwnerIsUser
            ?? (shape.Role == AccessRole.Admin && await identity.GetUserSummaryAsync(location.OwnerUserId, ct) is { Role: DeviceCloud.Identity.Contracts.GlobalRole.User });
        var pwa = await reader.ReadPwaFactsAsync(shape, location, nodeId, useCache: false, ct, known: new AccessFactsReader.PathHint(fixedPath?.Ancestors, ownerIsUser));
        return new Facts(location, pwa.Input, AccessEvaluator.EvaluateAll(pwa.Input), pwa.Ancestors, pwa.Slice, pwa.AssignedToOwner, ownerIsUser);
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

    /// <summary>Q37, authorization.md 8.2: an admin acting through an assignment leaves the same <c>authorization.admin.access</c> entry as <see cref="AuthorizationService"/>.</summary>
    private Task AuditAdminAccessAsync(CurrentPrincipal actor, Facts facts, Guid nodeId, CancellationToken ct)
    {
        if (facts.AdminAssignmentAction is not { } action)
            return Task.CompletedTask;
        var details = new Dictionary<string, string>
        {
            ["spaceId"] = facts.Location.SpaceId.ToString(),
            ["action"] = action,
            ["via"] = facts.AssignedToOwner ? "owner" : "space",
        };
        if (facts.AssignedToOwner)
            details["viaUserId"] = facts.Location.OwnerUserId.ToString();
        return audit.RecordAsync(new AuditRecord(time.GetUtcNow(), PrincipalOf(actor), AuthorizationAuditActions.AdminAccess, AuditOutcome.Succeeded,
            nodeId, facts.Location.SpaceId, details, null), ct);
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
