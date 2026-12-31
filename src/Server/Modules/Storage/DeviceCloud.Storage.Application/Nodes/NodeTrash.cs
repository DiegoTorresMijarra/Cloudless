using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Answer of <c>DELETE /api/nodes/{id}</c>: the trash root, how many Nodes went with it (the root included) and when it expires.</summary>
public sealed record TrashedNode(Guid TrashRootId, int NodeCount, DateTimeOffset ExpiresAt);

public sealed record TrashedByView(string Type, Guid Id, Guid UserId);

/// <summary>A trash root as the listing shows it. <c>OriginalPath</c> is <c>/Fotos/2026</c>: the names below the root of the Space, the Node's own last.</summary>
public sealed record TrashEntryView(
    Guid NodeId, string Name, string Kind, string OriginalPath, DateTimeOffset TrashedAt, TrashedByView? TrashedBy, DateTimeOffset ExpiresAt, long SizeBytes);

public sealed record TrashPage(IReadOnlyList<TrashEntryView> Items, string? NextCursor);

/// <summary>
/// Send to the trash, list it and restore (issue 0061, storage.md 6.4, 6.7). The transactions take the Space lock, then the subtree
/// (<c>FOR NO KEY UPDATE</c>, in Id order) and only then change state with one statement that rereads <c>NodeClosure</c>, so nothing created
/// before the locks escapes the marking and nothing created after them can hang from a trashed Node (the parent is taken <c>FOR SHARE</c>
/// and checked active). Authorization: <c>delete</c> to trash; <c>restore</c> on the Node plus <c>write</c> on its original parent to restore;
/// <c>read</c> of each entry to see it in the listing.
/// </summary>
public sealed class NodeTrash(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    NodeAccessGuard guard,
    IAuthorizationService authorization,
    IAuthorizationQueries authorizationQueries,
    ICursorProtector cursors,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    public Task<TrashedNode> TrashAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(() => TrashCoreAsync(principal, new NodeId(nodeId), sourceAddress, ct));

    private async Task<TrashedNode> TrashCoreAsync(CurrentPrincipal principal, NodeId id, string? sourceAddress, CancellationToken ct)
    {
        var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Delete, id.Value, sourceAddress, ct);
        TreePolicy.ValidateTrash(node); // the root of the Space and a Node already in the trash are reported before taking any lock
        var by = NodeAccessGuard.ToPrincipalRef(principal);
        var now = time.GetUtcNow();

        var (count, spaceId, trashDays) = await unitOfWork.ExecuteAsync(token => LockedAsync([id], id, async t =>
        {
            // Under the locks: another request may have trashed or purged it since it was read.
            var current = await nodes.GetAsync(id, t) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            TreePolicy.ValidateTrash(current);
            var space = await spaces.GetAsync(current.SpaceId, t) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            return (await nodes.TrashSubtreeAsync(id, by, now, t), current.SpaceId, space.TrashDays);
        }, token), ct);

        await audit.RecordAsync(new AuditRecord(now, NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.NodeTrashed, AuditOutcome.Succeeded, id.Value, null,
            new Dictionary<string, string> { ["name"] = node.Name.Value, ["nodeCount"] = count.ToString(CultureInfo.InvariantCulture) }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new NodeTrashed(id.Value, spaceId.Value, count), CancellationToken.None);
        return new TrashedNode(id.Value, count, now.AddDays(trashDays));
    }

    /// <summary>
    /// Trash of a File that must still hang below <paramref name="ancestorId"/> (issue 0103, storage.md 3.3): the ancestor is checked before the locks
    /// (cheap answer) and again under them, because a concurrent move may have taken the File out while this request waited. The same protocol as
    /// <see cref="TrashAsync"/> (6.4): Space lock, then subtree, then the state change. A result, never an exception, for what the caller can handle.
    /// </summary>
    public Task<TrashFileResult> TrashFileUnderAsync(CurrentPrincipal principal, Guid fileId, Guid ancestorId, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(() => TrashFileUnderCoreAsync(principal, new NodeId(fileId), new NodeId(ancestorId), ct));

    private async Task<TrashFileResult> TrashFileUnderCoreAsync(CurrentPrincipal principal, NodeId id, NodeId ancestorId, CancellationToken ct)
    {
        var node = await nodes.GetAsync(id, ct);
        if (node is null)
            return new TrashFileResult.NotFound();
        // Authorization first: nothing about the Node (kind, state, place) is told to a caller that cannot delete it.
        var access = await guard.RequireAsync(principal, NodeActions.Delete, id.Value, null, ct);
        if (!access.IsAllowed)
            return access.ErrorCode == StorageAuthorizationErrorCodes.NodeActionDenied ? new TrashFileResult.Denied() : new TrashFileResult.NotFound();
        if (node.Kind != NodeKind.File)
            return new TrashFileResult.NotAFile();
        if (node.State != NodeState.Active)
            return new TrashFileResult.AlreadyInTrash();
        // The File itself is not "below" itself, and an ancestor that does not exist cannot contain anything.
        if (ancestorId == id || await nodes.GetAsync(ancestorId, ct) is null || !await nodes.IsInSubtreeAsync(id, [ancestorId], ct))
            return new TrashFileResult.OutsideAncestor();
        var by = NodeAccessGuard.ToPrincipalRef(principal);
        var now = time.GetUtcNow();

        var outcome = await unitOfWork.ExecuteAsync(token => LockedAsync<(TrashFileResult? Early, SpaceId Space, int Count)>([id], id, async t =>
        {
            var current = await nodes.GetAsync(id, t);
            if (current is null)
                return (new TrashFileResult.NotFound(), default, 0);
            if (current.Kind != NodeKind.File)
                return (new TrashFileResult.NotAFile(), default, 0);
            if (current.State != NodeState.Active)
                return (new TrashFileResult.AlreadyInTrash(), default, 0);
            if (!await nodes.IsInSubtreeAsync(id, [ancestorId], t))
                return (new TrashFileResult.OutsideAncestor(), default, 0);
            return (null, current.SpaceId, await nodes.TrashSubtreeAsync(id, by, now, t));
        }, token), ct);
        if (outcome.Early is { } early)
            return early;

        await audit.RecordAsync(new AuditRecord(now, NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.NodeTrashed, AuditOutcome.Succeeded, id.Value, null,
            new Dictionary<string, string> { ["name"] = node.Name.Value, ["nodeCount"] = outcome.Count.ToString(CultureInfo.InvariantCulture) }, null), CancellationToken.None);
        await events.PublishAsync(new NodeTrashed(id.Value, outcome.Space.Value, outcome.Count), CancellationToken.None);
        return new TrashFileResult.Trashed(id.Value, outcome.Count);
    }

    /// <param name="limit">Null: <c>ListPageMaxSize</c>. Above it, it is capped.</param>
    public Task<TrashPage> ListAsync(CurrentPrincipal principal, Guid spaceId, int? limit, string? cursor, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(() => ListCoreAsync(principal, new SpaceId(spaceId), limit, cursor, ct));

    private async Task<TrashPage> ListCoreAsync(CurrentPrincipal principal, SpaceId spaceId, int? limit, string? cursor, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, null, ct);
        // Known leak, reviewed in E5: an unknown Space is 404 space_not_found for everybody, so its existence is told apart from a Space the caller cannot see.
        var space = await spaces.GetAsync(spaceId, ct) ?? throw new NodeException(SpaceErrorCodes.SpaceNotFound);
        if (limit is < 1)
            throw new NodeException(NodeErrorCodes.InvalidLimit, "limit must be at least 1.");
        var current = settings.Current;
        var max = current.ListPageMaxSize;
        var query = spaceId.Value.ToString("D");
        var page = await nodes.ListTrashAsync(spaceId, new TrashQuery(Math.Min(limit ?? max, max), DecodeCursor(principal, query, cursor)), ct);

        // One check per entry (the authorization has no batch form) but the data comes in three statements whatever the page size.
        var readable = new List<TrashEntry>(page.Items.Count);
        var coversAncestors = false; // the entries are of one Space: one such decision covers every ancestor of every entry
        foreach (var entry in page.Items)
            if (await authorization.AuthorizeAsync(principal, NodeActions.Read, entry.Id.Value, ct) is AuthorizationDecision.Allowed allowed)
            {
                readable.Add(entry);
                coversAncestors |= NodeAccessGuard.CoversAncestors(allowed.Basis);
            }

        IReadOnlyDictionary<NodeId, TrashEntryDetails> details = readable.Count == 0
            ? new Dictionary<NodeId, TrashEntryDetails>()
            : await nodes.DescribeTrashRootsAsync(readable.Select(e => e.Id).ToList(), ct);
        var parentIds = details.Values.SelectMany(d => d.Parents).Select(p => p.Id.Value).Distinct().ToList();
        var readableParents = coversAncestors ? parentIds.ToHashSet()
            : parentIds.Count == 0
            ? []
            : (await authorizationQueries.AuthorizeManyAsync(principal, NodeActions.Read, parentIds, ct))
                .Where(d => d.Value is AuthorizationDecision.Allowed).Select(d => d.Key).ToHashSet();
        var items = new List<TrashEntryView>(readable.Count);
        foreach (var entry in readable)
        {
            if (!details.TryGetValue(entry.Id, out var detail))
                continue; // purged between the two reads
            var path = OriginalPath(detail.Parents, readableParents, entry.Name.Value);
            items.Add(new TrashEntryView(entry.Id.Value, entry.Name.Value, entry.Kind.ToString().ToLowerInvariant(), path, entry.TrashedAt,
                entry.TrashedBy is { } by ? new TrashedByView(by.Type.ToString().ToLowerInvariant(), by.Id, by.OwnerUserId.Value) : null,
                entry.TrashedAt.AddDays(space.TrashDays), detail.SizeBytes));
        }
        return new TrashPage(items, page.NextCursor is null
            ? null
            : cursors.Protect(CursorPurpose.Trash, principal.UserId, query, page.NextCursor, current.CursorLifetime));
    }

    /// <summary><c>/a/…/b</c>: each run of ancestors the principal cannot read is one <c>…</c>, as in the breadcrumbs (storage.md 12.2).</summary>
    private static string OriginalPath(IReadOnlyList<TrashParent> parents, HashSet<Guid> readable, string name)
    {
        const string hidden = "…";
        var segments = new List<string>(parents.Count + 1);
        var previousHidden = false;
        foreach (var parent in parents)
        {
            var visible = readable.Contains(parent.Id.Value);
            if (visible || !previousHidden)
                segments.Add(visible ? parent.Name : hidden);
            previousHidden = !visible;
        }
        segments.Add(name);
        return "/" + string.Join('/', segments);
    }

    public Task RestoreAsync(CurrentPrincipal principal, Guid nodeId, string? newName, string? sourceAddress, CancellationToken ct) =>
        NodeUseCases.TranslateAsync(async () =>
        {
            await RestoreCoreAsync(principal, new NodeId(nodeId), newName, sourceAddress, ct);
            return 0;
        });

    private async Task RestoreCoreAsync(CurrentPrincipal principal, NodeId id, string? newName, string? sourceAddress, CancellationToken ct)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var name = newName is null ? (NodeName?)null : NodeName.Create(newName);
        var node = await nodes.GetAsync(id, ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Restore, id.Value, sourceAddress, ct);
        EnsureTrashRoot(node);
        var parentId = node.ParentId ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        await RequireAsync(principal, NodeActions.Write, parentId.Value, sourceAddress, ct);

        var (count, spaceId) = await unitOfWork.ExecuteAsync(token => LockedAsync([id, parentId], id, async t =>
        {
            var current = await nodes.GetAsync(id, t) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            EnsureTrashRoot(current);
            if (current.PurgeStartedAt is not null)
                throw new StorageDomainException(StorageErrorCodes.PurgeInProgress, "The purge of this Node has started: it cannot be restored.");

            Node parent;
            try
            {
                parent = await nodes.LockParentForInsertAsync(parentId, t) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
            }
            catch (StorageDomainException e) when (e.Code == StorageErrorCodes.NodeInTrash)
            {
                throw new StorageDomainException(StorageErrorCodes.ParentInTrash, "The original parent is in the trash: restore it first.");
            }

            var target = name ?? current.Name;
            if (await nodes.FindActiveChildAsync(parent.Id, target.NormalizedName, t) is { } clash && clash.Id != id)
                throw new StorageDomainException(StorageErrorCodes.NameConflict);
            if (current.Kind == NodeKind.DeviceRoot && current.DeviceId is { } device
                && await nodes.FindDeviceRootAsync(current.SpaceId, device, t) is { } other && other.Id != id)
                throw new StorageDomainException(StorageErrorCodes.DeviceRootConflict, "The Device already has an active DeviceRoot in this Space.");

            return (await nodes.RestoreSubtreeAsync(id, parent.Id, target, t), current.SpaceId);
        }, token), ct);

        await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.NodeRestored, AuditOutcome.Succeeded, id.Value, null,
            new Dictionary<string, string> { ["name"] = (name ?? node.Name).Value, ["nodeCount"] = count.ToString(CultureInfo.InvariantCulture) }, sourceAddress), CancellationToken.None);
        await events.PublishAsync(new NodeRestored(id.Value, spaceId.Value, count), CancellationToken.None);
    }

    /// <summary>The tree lock of the Spaces of <paramref name="ids"/> and the subtree of <paramref name="subtree"/>, revalidated (6.4, issue 0178).</summary>
    private Task<T> LockedAsync<T>(IReadOnlyList<NodeId> ids, NodeId subtree, Func<CancellationToken, Task<T>> act, CancellationToken ct) =>
        TreeLockRevalidation.ExecuteAsync(nodes, unitOfWork, settings.Current.TreeLockRevalidationAttempts, ids,
            t => nodes.LockSubtreeForUpdateAsync(subtree, t), act, ct);

    private static void EnsureTrashRoot(Node node)
    {
        if (!node.IsTrashed)
            throw new StorageDomainException(StorageErrorCodes.NotInTrash);
        if (node.TrashRootId != node.Id)
            throw new StorageDomainException(StorageErrorCodes.NotATrashRoot, "Restore the Node that was sent to the trash, not what went with it.");
    }

    private async Task RequireAsync(CurrentPrincipal principal, string action, Guid nodeId, string? sourceAddress, CancellationToken ct)
    {
        var access = await guard.RequireAsync(principal, action, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
    }

    /// <summary>The position inside the cursor is what the repository issued (<c>ticks|id</c> of the last entry).</summary>
    private string? DecodeCursor(CurrentPrincipal principal, string query, string? cursor) =>
        string.IsNullOrEmpty(cursor)
            ? null
            : cursors.Unprotect(CursorPurpose.Trash, principal.UserId, query, cursor)
                ?? throw new NodeException(NodeErrorCodes.InvalidCursor, "The cursor is not valid.");
}
