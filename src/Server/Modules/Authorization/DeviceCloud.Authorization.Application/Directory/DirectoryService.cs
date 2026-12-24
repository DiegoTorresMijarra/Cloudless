using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Authorization.Application.Directory;

/// <summary>A user or a group found by the directory. <c>DisplayName</c> is only set for users.</summary>
public sealed record PrincipalHit(string Type, Guid Id, string Name, string? DisplayName);

/// <summary>The principal through which the actor reaches a shared Node: their own ACE or one of their groups.</summary>
public sealed record SharedVia(string Type, Guid Id, string Name);

/// <summary><c>Kind</c> is <c>folder</c>, <c>file</c> or <c>deviceroot</c>; <c>Actions</c> are the effective ones (authorization.md 5.1).</summary>
public sealed record SharedItem(Guid NodeId, Guid SpaceId, string Name, string Kind, SharedVia Via, IReadOnlyList<string> Actions);

public sealed record SharedPage(IReadOnlyList<SharedItem> Items, string? NextCursor);

/// <summary>
/// Directory of principals (Q59: any interactive user finds the active users and the groups to share with) and «shared with me» (issue 0087).
/// The effective read of every candidate Node is evaluated with the algorithm of 5.1 over the same facts as <see cref="AuthorizationService"/>, so a
/// deny, an inheritance cut or a Node in the trash hides it. A page can therefore hold fewer items than the limit while <c>NextCursor</c> is set.
/// </summary>
public sealed class DirectoryService(
    IStorageQueries storage,
    IIdentityQueries identity,
    INodeAclRepository acls,
    IGroupRepository groups,
    IAdminAssignmentRepository assignments,
    IAuthorizationUnitOfWork unitOfWork,
    IAuthorizationSettings settings,
    IAuthorizationRequestCache cache,
    IAuditLog audit,
    TimeProvider time)
{
    public const int MaxDirectoryResults = 50;
    public const string InvalidCursor = "invalid_cursor";

    private readonly AccessFactsReader reader = new(storage, identity, acls, groups, assignments, unitOfWork, settings, cache);

    /// <summary><paramref name="type"/> is <c>user</c>, <c>group</c> or null (both). Names match by case-insensitive substring; users first, at most 50 in total.</summary>
    public async Task<AclResult<IReadOnlyList<PrincipalHit>>> SearchPrincipalsAsync(CurrentPrincipal actor, string? q, string? type, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (type is not (null or "user" or "group")) return AclResult<IReadOnlyList<PrincipalHit>>.Fail(AclErrors.InvalidPrincipalType);

        var term = q?.Trim() ?? "";
        var hits = new List<PrincipalHit>();
        if (type is null or "user")
        {
            var users = await identity.ListUsersAsync(new IdentityUserFilter(Status: IdentityUserStatus.Active, Take: 500), ct);
            hits.AddRange(users
                .Where(u => Matches(u.UserName, term) || (u.DisplayName is not null && Matches(u.DisplayName, term)))
                .Take(MaxDirectoryResults)
                .Select(u => new PrincipalHit("user", u.Id, u.UserName, u.DisplayName)));
        }

        if ((type is null or "group") && hits.Count < MaxDirectoryResults)
        {
            var page = await groups.ListAsync(new GroupQuery(null, new PageRequest(null, MaxDirectoryResults - hits.Count), term.Length == 0 ? null : term), ct);
            hits.AddRange(page.Items.Select(g => new PrincipalHit("group", g.Id, g.Name, null)));
        }

        return AclResult<IReadOnlyList<PrincipalHit>>.Ok(hits.Take(MaxDirectoryResults).ToList());
    }

    /// <summary>Nodes of other users' Spaces on which the actor has effective <c>read</c> through an ACE (never through ownership or administration).</summary>
    public async Task<AclResult<SharedPage>> ListSharedWithMeAsync(CurrentPrincipal actor, string? cursor, int? limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await CheckAuthorizationRestSession.RefuseDeviceAsync(audit, time, actor, StorageAuditActions.AccessDenied, null, ct) is { } refused)
            return AclResult<SharedPage>.Fail(refused);

        if (cursor is not null && !Guid.TryParse(cursor, out _)) return AclResult<SharedPage>.Fail(InvalidCursor);

        var max = settings.Current.SharedWithMePageMaxSize;
        var take = Math.Clamp(limit ?? max, 1, max);
        var userGroups = await groups.ListGroupIdsOfUserAsync(actor.UserId, ct);
        var page = await acls.ListSharedWithAsync(actor.UserId, userGroups, new PageRequest(cursor, take), ct);

        var candidates = new List<(SharedEntry Entry, NodeLocation Location, EvaluationTrace Trace, NodeActions Actions)>();
        foreach (var entry in page.Items)
        {
            if (await storage.GetNodeLocationAsync(entry.NodeId, ct) is not { State: StorageNodeState.Active } location || location.OwnerUserId == actor.UserId)
                continue;

            var shape = AccessFactsReader.ShapeOf(actor, location);
            var facts = await reader.ReadPwaFactsAsync(shape, location, entry.NodeId, useCache: false, ct);
            var results = AccessEvaluator.EvaluateAll(facts.Input);
            if (results[NodeActions.Read] is not EvaluationResult.Allowed { Basis: AccessBasis.Acl } read) continue;

            var actions = results.Where(r => r.Value is EvaluationResult.Allowed).Aggregate(NodeActions.None, (m, r) => m | r.Key);
            candidates.Add((entry, location, read.Trace, actions));
        }

        var names = candidates.Count == 0
            ? new Dictionary<Guid, string>()
            : (await storage.GetNodeNamesAsync(candidates.Select(c => c.Entry.NodeId).ToList(), ct)).ToDictionary(p => p.Key, p => p.Value);
        var items = new List<SharedItem>();
        foreach (var (entry, location, trace, actions) in candidates)
        {
            var via = await ResolveViaAsync(actor.UserId, trace, ct);
            if (via is null) continue;
            var kind = location.Kind switch { StorageNodeKind.File => "file", StorageNodeKind.DeviceRoot => "deviceroot", _ => "folder" };
            items.Add(new SharedItem(entry.NodeId, entry.SpaceId, names.GetValueOrDefault(entry.NodeId, ""), kind, via, NodeActionCatalog.NamesOf(actions)));
        }

        return AclResult<SharedPage>.Ok(new SharedPage(items, page.NextCursor));
    }

    private async Task<SharedVia?> ResolveViaAsync(Guid user, EvaluationTrace trace, CancellationToken ct)
    {
        var granting = trace.DecidingAces.Where(a => a.Grants(NodeActions.Read)).ToList();
        if (granting.FirstOrDefault(a => a.Principal.Type == AcePrincipalType.User && a.Principal.Id == user) is { } own)
        {
            var summary = await identity.GetUserSummaryAsync(own.Principal.Id, ct);
            return new SharedVia("user", user, summary?.UserName ?? "");
        }

        if (granting.FirstOrDefault(a => a.Principal.Type == AcePrincipalType.Group) is { } group)
        {
            var found = await groups.GetAsync(group.Principal.Id, ct);
            return new SharedVia("group", group.Principal.Id, found?.Name ?? "");
        }

        return null;
    }

    private static bool Matches(string value, string term) => term.Length == 0 || value.Contains(term, StringComparison.OrdinalIgnoreCase);
}
