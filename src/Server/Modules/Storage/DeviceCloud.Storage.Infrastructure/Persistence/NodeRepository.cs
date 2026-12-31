using System.Globalization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// <see cref="INodeRepository"/> over PostgreSQL. The closure is maintained with explicit SQL (storage.md section 3.1) and the
/// locks follow the protocol of section 6.4: advisory lock of the Space, <c>FOR SHARE</c> on the parent of an insert,
/// <c>FOR NO KEY UPDATE</c> on the Nodes of a trash or restore and <c>FOR UPDATE</c> only for purge (N1), always in ascending
/// <c>Id</c> order (the order of PostgreSQL's <c>uuid</c>, not of <see cref="Guid.CompareTo(Guid)"/>).
/// </summary>
internal sealed class NodeRepository(StorageDbContext db, TimeProvider time, IStorageLockHook hook) : INodeRepository, ISpaceContentPurger
{

    public async Task<Node?> GetAsync(NodeId id, CancellationToken ct) =>
        (await db.Nodes.AsNoTracking().FirstOrDefaultAsync(n => n.Id == id.Value, ct))?.ToDomain();

    public async Task<Node?> FindActiveChildAsync(NodeId parentId, string normalizedName, CancellationToken ct) =>
        (await db.Nodes.AsNoTracking().FirstOrDefaultAsync(
            n => n.ParentId == parentId.Value && n.NormalizedName == normalizedName && n.State == NodeState.Active, ct))?.ToDomain();

    public async Task<IReadOnlySet<string>> FindActiveChildNamesAsync(NodeId parentId, IReadOnlyCollection<string> normalizedNames, CancellationToken ct)
    {
        var names = normalizedNames.ToArray();
        var taken = await db.Nodes.AsNoTracking()
            .Where(n => n.ParentId == parentId.Value && n.State == NodeState.Active && names.Contains(n.NormalizedName))
            .Select(n => n.NormalizedName).ToListAsync(ct);
        return taken.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<Page<NodeListItem>> ListChildrenAsync(NodeId parentId, ChildrenQuery query, CancellationToken ct)
    {
        var q = db.Nodes.AsNoTracking().Where(n => n.ParentId == parentId.Value && n.State == NodeState.Active);
        if (query.Cursor is { } cursor)
            q = q.Where(n => n.NormalizedName.CompareTo(cursor) > 0);
        var rows = await q.OrderBy(n => n.NormalizedName).Take(query.PageSize + 1).ToListAsync(ct);
        var more = rows.Count > query.PageSize;
        var page = rows.Take(query.PageSize).ToList();
        return new Page<NodeListItem>(
            page.Select(r => new NodeListItem(new NodeId(r.Id), r.Kind, NodeName.Create(r.Name), r.DeviceId is { } d ? new DeviceId(d) : null, r.UpdatedAt)).ToList(),
            more ? page[^1].NormalizedName : null);
    }

    public async Task<IReadOnlyList<NodeAncestor>> GetAncestorsAsync(NodeId id, CancellationToken ct)
    {
        var rows = await db.NodeClosure.AsNoTracking().Where(c => c.DescendantId == id.Value)
            .Join(db.Nodes.AsNoTracking(), c => c.AncestorId, n => n.Id, (c, n) => new { c.Depth, Node = n })
            .OrderBy(x => x.Depth).ToListAsync(ct);
        return rows.Select(x => new NodeAncestor(x.Node.ToDomain(), x.Depth)).ToList();
    }

    public async Task<SubtreeStats> GetSubtreeStatsAsync(NodeId root, CancellationToken ct)
    {
        var id = root.Value;
        var below = db.NodeClosure.AsNoTracking().Where(c => c.AncestorId == id && c.Depth > 0);
        var height = await below.Select(c => (int?)c.Depth).MaxAsync(ct) ?? 0;
        var hasDeviceRoot = await below.Join(db.Nodes.AsNoTracking(), c => c.DescendantId, n => n.Id, (c, n) => n.Kind).AnyAsync(k => k == NodeKind.DeviceRoot, ct);
        return new SubtreeStats(height, hasDeviceRoot);
    }

    public Task<bool> IsInSubtreeAsync(NodeId node, IReadOnlyCollection<NodeId> roots, CancellationToken ct)
    {
        var ids = roots.Select(r => r.Value).ToArray();
        return db.NodeClosure.AsNoTracking().AnyAsync(c => c.DescendantId == node.Value && ids.Contains(c.AncestorId), ct);
    }

    public Task AddAsync(Node node, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(async () =>
        {
            await Transactions.AtomicAsync(db, async () =>
            {
                var row = NodeRow.From(node);
                db.Nodes.Add(row);
                await db.SaveChangesAsync(ct);
                db.Entry(row).State = EntityState.Detached;
                var id = node.Id.Value;
                var parent = node.ParentId?.Value;
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO storage.node_closure ("AncestorId", "DescendantId", "Depth")
                    SELECT "AncestorId", {id}, "Depth" + 1 FROM storage.node_closure WHERE "DescendantId" = {parent}
                    UNION ALL SELECT {id}, {id}, 0
                    """, ct);
            }, ct);
            return 0;
        });

    public async Task<int> CountSubtreeAsync(NodeId root, int limit, CancellationToken ct)
    {
        var id = root.Value;
        var rows = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value"
            FROM (SELECT 1 FROM storage.node_closure WHERE "AncestorId" = {id} LIMIT {limit}) s
            """).ToListAsync(ct);
        return rows[0];
    }

    public async Task<IReadOnlyList<NodeId>> ListSubtreeIdsAsync(NodeId root, int limit, CancellationToken ct)
    {
        var id = root.Value;
        var rows = await db.Database.SqlQuery<Guid>($"""
            SELECT "DescendantId" AS "Value" FROM storage.node_closure WHERE "AncestorId" = {id} LIMIT {limit}
            """).ToListAsync(ct);
        return rows.ConvertAll(row => new NodeId(row));
    }

    public async Task<SubtreeTransfer> GetSubtreeTransferAsync(NodeId root, CancellationToken ct)
    {
        var id = root.Value;
        var rows = await db.Database.SqlQuery<SubtreeTransferRow>($"""
            SELECT count(*)::int AS "Nodes",
                   COALESCE(sum(v."Bytes"), 0)::bigint AS "Bytes",
                   count(*) FILTER (WHERE n."State" = 'Trashed')::int AS "TrashedNodes",
                   COALESCE(bool_or(n."PurgeStartedAt" IS NOT NULL), false) AS "PurgeInProgress"
            FROM storage.node_closure c
            JOIN storage.nodes n ON n."Id" = c."DescendantId"
            LEFT JOIN LATERAL (SELECT sum(f."Size") AS "Bytes" FROM storage.file_versions f WHERE f."NodeId" = n."Id") v ON TRUE
            WHERE c."AncestorId" = {id}
            """).ToListAsync(ct);
        return new SubtreeTransfer(rows[0].Nodes, rows[0].Bytes, rows[0].TrashedNodes, rows[0].PurgeInProgress);
    }

    private sealed record SubtreeTransferRow(int Nodes, long Bytes, int TrashedNodes, bool PurgeInProgress);

    public Task MoveAsync(NodeId id, NodeId newParentId, NodeName name, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(async () =>
        {
            await Transactions.AtomicAsync(db, async () =>
            {
                var node = id.Value;
                var parent = newParentId.Value;
                var inside = await db.NodeClosure.AnyAsync(c => c.AncestorId == node && c.DescendantId == parent, ct);
                if (inside)
                    throw new StorageDomainException(StorageErrorCodes.InvalidMove, "A Node cannot be moved into itself or its own subtree.");
                var now = time.GetUtcNow();
                var changed = await db.Database.ExecuteSqlAsync($"""
                    UPDATE storage.nodes SET "ParentId" = {parent}, "Name" = {name.Value}, "NormalizedName" = {name.NormalizedName}, "UpdatedAt" = {now}
                    WHERE "Id" = {node}
                    """, ct);
                if (changed == 0) throw new InvalidOperationException($"Node {node} does not exist.");
                // Cut the subtree from its old ancestors and hang it from the new parent (storage.md section 3.1).
                await db.Database.ExecuteSqlAsync($"""
                    DELETE FROM storage.node_closure
                    WHERE "DescendantId" IN (SELECT "DescendantId" FROM storage.node_closure WHERE "AncestorId" = {node})
                      AND "AncestorId" IN (SELECT "AncestorId" FROM storage.node_closure WHERE "DescendantId" = {node} AND "AncestorId" <> {node})
                    """, ct);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO storage.node_closure ("AncestorId", "DescendantId", "Depth")
                    SELECT sup."AncestorId", sub."DescendantId", sup."Depth" + sub."Depth" + 1
                    FROM storage.node_closure sup CROSS JOIN storage.node_closure sub
                    WHERE sup."DescendantId" = {parent} AND sub."AncestorId" = {node}
                    """, ct);
                // Between Spaces the whole subtree, trashed Nodes included, takes the Space of its new parent; otherwise no row matches.
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE storage.nodes n SET "SpaceId" = p."SpaceId"
                    FROM storage.nodes p, storage.node_closure c
                    WHERE p."Id" = {parent} AND c."AncestorId" = {node} AND c."DescendantId" = n."Id" AND n."SpaceId" <> p."SpaceId"
                    """, ct);
            }, ct);
            return 0;
        });

    public Task RenameAsync(NodeId id, NodeName name, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(async () =>
        {
            var node = id.Value;
            var now = time.GetUtcNow();
            var changed = await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.nodes SET "Name" = {name.Value}, "NormalizedName" = {name.NormalizedName}, "UpdatedAt" = {now} WHERE "Id" = {node}
                """, ct);
            if (changed == 0) throw new InvalidOperationException($"Node {node} does not exist.");
            return 0;
        });

    // ---- locks ---------------------------------------------------------------------------------------------------------------

    public async Task LockTreeAsync(SpaceId space, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockTreeAsync));
        await hook.AfterLockAsync(StorageLockPoints.BeforeTree, space.Value.ToString("D"), ct);
        var key = $"storage:space:{space.Value:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        await hook.AfterLockAsync(StorageLockPoints.Tree, space.Value.ToString("D"), ct);
        await GateSpacesAsync([space.Value], ct);
    }

    /// <summary>
    /// N4 of 6.14: a Space that is being deleted accepts no writer. Every primitive that starts a write locks the Space row <c>FOR SHARE</c> (level 2 of 6.4) and
    /// checks its state under that lock; the transition to <c>Deleting</c> takes <c>FOR NO KEY UPDATE</c>, so it waits for the writers in flight and the ones
    /// that come later see the state it committed. (The foreign key of a Node only takes <c>FOR KEY SHARE</c>, which does not conflict with that: the check
    /// has to be explicit.) A Space that no longer exists means its deletion finished.
    /// </summary>
    private async Task GateSpacesAsync(IEnumerable<Guid> spaceIds, CancellationToken ct)
    {
        foreach (var id in spaceIds.Distinct().OrderBy(i => i.ToString("D"), StringComparer.Ordinal))
        {
            var states = await db.Database.SqlQuery<string>($"SELECT s.\"State\" AS \"Value\" FROM storage.spaces s WHERE s.\"Id\" = {id} FOR SHARE").ToListAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.SpaceRow, id.ToString("D"), ct);
            if (states.Count == 0 || states[0] != nameof(SpaceState.Active))
                throw new StorageDomainException(StorageErrorCodes.SpaceDeleting, "The Space is being deleted.");
        }
    }

    /// <summary>
    /// A writer without the tree lock read the Space of the Node before waiting for its row: if a move between Spaces committed meanwhile, the
    /// state that counts is the one of the Space it is in now. Out of the level order of storage.md 6.4; a deadlock is retried (40P01).
    /// </summary>
    private Task GateMovedAsync(HashSet<Guid> gated, Guid spaceId, CancellationToken ct) =>
        gated.Add(spaceId) ? GateSpacesAsync([spaceId], ct) : Task.CompletedTask;

    private async Task<Dictionary<Guid, Guid>> SpacesOfAsync(IEnumerable<Guid> nodeIds, CancellationToken ct)
    {
        var ids = nodeIds.Distinct().ToArray();
        var rows = await RawSql.QueryAsync(db, "SELECT \"Id\", \"SpaceId\" FROM storage.nodes WHERE \"Id\" = ANY(@ids)",
            r => (Id: r.GetGuid(0), Space: r.GetGuid(1)), ct, ("ids", ids));
        return rows.ToDictionary(x => x.Id, x => x.Space);
    }

    public async Task<Node?> LockParentForInsertAsync(NodeId parentId, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockParentForInsertAsync));
        var id = parentId.Value;
        var gated = (await SpacesOfAsync([id], ct)).Values.ToHashSet();
        await GateSpacesAsync(gated, ct);
        var rows = await db.Nodes.FromSql($"SELECT n.*, n.xmin FROM storage.nodes n WHERE n.\"Id\" = {id} FOR SHARE").AsNoTracking().ToListAsync(ct);
        await hook.AfterLockAsync(StorageLockPoints.ParentForInsert, id.ToString("D"), ct);
        if (rows.Count == 0) return null;
        await GateMovedAsync(gated, rows[0].SpaceId, ct);
        // The check happens under the lock: a trash that committed before is visible, one that comes later waits for us.
        if (rows[0].State != NodeState.Active)
            throw new StorageDomainException(StorageErrorCodes.NodeInTrash, "The parent is in the trash.");
        return rows[0].ToDomain();
    }

    public async Task<Node?> LockForUpdateAsync(NodeId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockForUpdateAsync));
        var value = id.Value;
        var gated = (await SpacesOfAsync([value], ct)).Values.ToHashSet();
        await GateSpacesAsync(gated, ct);
        var rows = await db.Nodes.FromSql($"SELECT n.*, n.xmin FROM storage.nodes n WHERE n.\"Id\" = {value} FOR NO KEY UPDATE").AsNoTracking().ToListAsync(ct);
        await hook.AfterLockAsync(StorageLockPoints.ForUpdate, value.ToString("D"), ct);
        if (rows.Count == 0) return null;
        await GateMovedAsync(gated, rows[0].SpaceId, ct);
        return rows[0].ToDomain();
    }

    public async Task LockSubtreeForUpdateAsync(NodeId root, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockSubtreeForUpdateAsync));
        await LockSubtreeAsync(root.Value, "FOR NO KEY UPDATE", ct);
    }

    /// <summary>
    /// Locks every Node of the subtree. In READ COMMITTED a locking SELECT that waits for a row keeps the snapshot it started with, so a
    /// folder created under a Node of the subtree while we waited (<c>EnsureFolderPathAsync</c> commits one segment at a time) is not in
    /// the set we got back. The statement is repeated, each time with a fresh snapshot, until it locks nothing new: from then on
    /// every Node that is in the subtree is locked and a later insert under it waits for us (storage.md 6.4).
    /// </summary>
    private async Task LockSubtreeAsync(Guid root, string mode, CancellationToken ct)
    {
        var locked = new HashSet<Guid>();
        while (true)
        {
            var ids = mode == "FOR UPDATE"
                ? await db.Database.SqlQuery<Guid>($"""
                    SELECT n."Id" AS "Value" FROM storage.nodes n JOIN storage.node_closure c ON c."DescendantId" = n."Id"
                    WHERE c."AncestorId" = {root} ORDER BY n."Id" FOR UPDATE OF n
                    """).ToListAsync(ct)
                : await db.Database.SqlQuery<Guid>($"""
                    SELECT n."Id" AS "Value" FROM storage.nodes n JOIN storage.node_closure c ON c."DescendantId" = n."Id"
                    WHERE c."AncestorId" = {root} ORDER BY n."Id" FOR NO KEY UPDATE OF n
                    """).ToListAsync(ct);
            var before = locked.Count;
            locked.UnionWith(ids);
            if (locked.Count == before) break;
        }
        await hook.AfterLockAsync(StorageLockPoints.Subtree, root.ToString("D"), ct);
    }

    public async Task<IReadOnlyList<Node>> LockNodesInOrderAsync(IReadOnlyList<NodeLockRequest> requests, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockNodesInOrderAsync));
        // One lock per Node, the strongest requested, in the order PostgreSQL sorts uuid (byte order = ordinal order of the hex text).
        var ordered = requests.GroupBy(r => r.Id.Value)
            .Select(g => (Id: g.Key, Mode: g.Any(r => r.Mode == NodeLockMode.Update) ? NodeLockMode.Update : NodeLockMode.Share))
            .OrderBy(x => x.Id.ToString("D"), StringComparer.Ordinal);
        var gated = (await SpacesOfAsync(requests.Select(r => r.Id.Value), ct)).Values.ToHashSet();
        await hook.AfterLockAsync(StorageLockPoints.BeforeOrderedNodes, string.Join(',', requests.Select(r => r.Id.Value.ToString("D"))), ct);
        await GateSpacesAsync(gated, ct);
        var locked = new List<Node>();
        foreach (var (id, mode) in ordered)
        {
            var rows = mode == NodeLockMode.Update
                ? await db.Nodes.FromSql($"SELECT n.*, n.xmin FROM storage.nodes n WHERE n.\"Id\" = {id} FOR NO KEY UPDATE").AsNoTracking().ToListAsync(ct)
                : await db.Nodes.FromSql($"SELECT n.*, n.xmin FROM storage.nodes n WHERE n.\"Id\" = {id} FOR SHARE").AsNoTracking().ToListAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.OrderedNode, id.ToString("D"), ct);
            if (rows.Count == 0) continue;
            await GateMovedAsync(gated, rows[0].SpaceId, ct);
            locked.Add(rows[0].ToDomain());
        }
        return locked;
    }

    // ---- trash ---------------------------------------------------------------------------------------------------------------

    public Task<int> TrashSubtreeAsync(NodeId root, PrincipalRef by, DateTimeOffset at, CancellationToken ct)
    {
        var id = root.Value;
        var when = at.ToUniversalTime();
        var type = by.Type.ToString();
        var principal = by.Id;
        var owner = by.OwnerUserId.Value;
        // One statement that rereads the closure: what was inserted before the lock is included, nothing is lost (section 6.4).
        return db.Database.ExecuteSqlAsync($"""
            UPDATE storage.nodes n SET "State" = 'Trashed', "TrashedAt" = {when}, "TrashedByType" = {type}, "TrashedById" = {principal},
                "TrashedByUserId" = {owner}, "TrashRootId" = {id}, "UpdatedAt" = {when}
            FROM storage.node_closure c
            WHERE c."AncestorId" = {id} AND c."DescendantId" = n."Id" AND n."State" = 'Active'
            """, ct);
    }

    public Task<int> RestoreSubtreeAsync(NodeId trashRoot, NodeId parentId, NodeName name, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(() => Transactions.AtomicAsync(db, async () =>
        {
            var root = trashRoot.Value;
            var parent = parentId.Value;
            var now = time.GetUtcNow();
            var rootRows = await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.nodes SET "State" = 'Active', "TrashedAt" = NULL, "TrashedByType" = NULL, "TrashedById" = NULL,
                    "TrashedByUserId" = NULL, "TrashRootId" = NULL, "ParentId" = {parent}, "Name" = {name.Value},
                    "NormalizedName" = {name.NormalizedName}, "UpdatedAt" = {now}
                WHERE "Id" = {root} AND "State" = 'Trashed'
                """, ct);
            var rest = await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.nodes SET "State" = 'Active', "TrashedAt" = NULL, "TrashedByType" = NULL, "TrashedById" = NULL,
                    "TrashedByUserId" = NULL, "TrashRootId" = NULL, "UpdatedAt" = {now}
                WHERE "TrashRootId" = {root} AND "State" = 'Trashed'
                """, ct);
            if (rootRows > 0)
            {
                // The restored root hangs from a (possibly different) parent: rewrite its closure like a move.
                await db.Database.ExecuteSqlAsync($"""
                    DELETE FROM storage.node_closure
                    WHERE "DescendantId" IN (SELECT "DescendantId" FROM storage.node_closure WHERE "AncestorId" = {root})
                      AND "AncestorId" IN (SELECT "AncestorId" FROM storage.node_closure WHERE "DescendantId" = {root} AND "AncestorId" <> {root})
                    """, ct);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO storage.node_closure ("AncestorId", "DescendantId", "Depth")
                    SELECT sup."AncestorId", sub."DescendantId", sup."Depth" + sub."Depth" + 1
                    FROM storage.node_closure sup CROSS JOIN storage.node_closure sub
                    WHERE sup."DescendantId" = {parent} AND sub."AncestorId" = {root}
                    """, ct);
            }
            return rootRows + rest;
        }, ct));

    public async Task<Page<TrashEntry>> ListTrashAsync(SpaceId space, TrashQuery query, CancellationToken ct)
    {
        var spaceId = space.Value;
        var take = query.PageSize + 1;
        List<NodeRow> rows;
        if (query.Cursor is { } cursor)
        {
            var parts = cursor.Split('|');
            var at = new DateTimeOffset(long.Parse(parts[0], CultureInfo.InvariantCulture), TimeSpan.Zero);
            var last = Guid.Parse(parts[1]);
            rows = await db.Nodes.FromSql($"""
                SELECT n.*, n.xmin FROM storage.nodes n
                WHERE n."SpaceId" = {spaceId} AND n."State" = 'Trashed' AND n."TrashRootId" = n."Id"
                  AND (n."TrashedAt", n."Id") < ({at}, {last})
                ORDER BY n."TrashedAt" DESC, n."Id" DESC LIMIT {take}
                """).AsNoTracking().ToListAsync(ct);
        }
        else
        {
            rows = await db.Nodes.FromSql($"""
                SELECT n.*, n.xmin FROM storage.nodes n
                WHERE n."SpaceId" = {spaceId} AND n."State" = 'Trashed' AND n."TrashRootId" = n."Id"
                ORDER BY n."TrashedAt" DESC, n."Id" DESC LIMIT {take}
                """).AsNoTracking().ToListAsync(ct);
        }
        var more = rows.Count > query.PageSize;
        var page = rows.Take(query.PageSize).ToList();
        var items = page.Select(r =>
        {
            var node = r.ToDomain();
            return new TrashEntry(node.Id, node.Kind, node.Name, node.ParentId, r.TrashedAt!.Value, node.TrashedBy);
        }).ToList();
        var next = more ? string.Create(CultureInfo.InvariantCulture, $"{page[^1].TrashedAt!.Value.UtcTicks}|{page[^1].Id:D}") : null;
        return new Page<TrashEntry>(items, next);
    }

    public async Task<IReadOnlyDictionary<NodeId, TrashEntryDetails>> DescribeTrashRootsAsync(IReadOnlyCollection<NodeId> roots, CancellationToken ct)
    {
        if (roots.Count == 0) return new Dictionary<NodeId, TrashEntryDetails>();
        var ids = roots.Select(r => r.Value).Distinct().ToArray();
        // The ancestors, from the top, without the root Node of the Space (its name is the Space's, not part of the path).
        var names = await RawSql.QueryAsync(db, """
            SELECT c."DescendantId", n."Name", c."AncestorId"
            FROM storage.node_closure c JOIN storage.nodes n ON n."Id" = c."AncestorId"
            WHERE c."DescendantId" = ANY(@ids) AND c."Depth" > 0 AND n."ParentId" IS NOT NULL
            ORDER BY c."DescendantId", c."Depth" DESC
            """, r => (Root: r.GetGuid(0), Name: r.GetString(1), Id: r.GetGuid(2)), ct, ("ids", ids));
        var sizes = await RawSql.QueryAsync(db, """
            SELECT c."AncestorId", COALESCE(SUM(v."Size"), 0)::bigint
            FROM storage.node_closure c JOIN storage.file_versions v ON v."NodeId" = c."DescendantId"
            WHERE c."AncestorId" = ANY(@ids)
            GROUP BY c."AncestorId"
            """, r => (Root: r.GetGuid(0), Size: r.GetInt64(1)), ct, ("ids", ids));
        var existing = await db.Nodes.AsNoTracking().Where(n => ids.Contains(n.Id)).Select(n => n.Id).ToListAsync(ct);
        var namesByRoot = names.GroupBy(x => x.Root).ToDictionary(g => g.Key, g => (IReadOnlyList<TrashParent>)g.Select(x => new TrashParent(new NodeId(x.Id), x.Name)).ToList());
        var sizeByRoot = sizes.ToDictionary(x => x.Root, x => x.Size);
        return existing.ToDictionary(id => new NodeId(id),
            id => new TrashEntryDetails(namesByRoot.GetValueOrDefault(id, []), sizeByRoot.GetValueOrDefault(id)));
    }

    public async Task<IReadOnlyList<NodeId>> ListExpiredTrashRootsAsync(DateTimeOffset now, int batch, CancellationToken ct)
    {
        var at = now.ToUniversalTime();
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT n."Id" AS "Value" FROM storage.nodes n JOIN storage.spaces s ON s."Id" = n."SpaceId"
            WHERE n."State" = 'Trashed' AND n."TrashRootId" = n."Id"
              AND (n."PurgeStartedAt" IS NOT NULL OR n."TrashedAt" + make_interval(days => s."TrashDays") < {at})
            ORDER BY n."TrashedAt", n."Id" LIMIT {batch}
            """).ToListAsync(ct);
        return ids.Select(i => new NodeId(i)).ToList();
    }

    /// <summary>
    /// One batch of the purge of a trash root (storage.md 6.4, 6.7). The first batch (no <c>PurgeStartedAt</c> yet) locks the whole subtree
    /// <c>FOR UPDATE</c> in Id order, the root included, so it cannot invert the order of a writer that took a descendant first (N1), and then marks
    /// the root. Later batches lock only the root and their own rows, again in one statement in Id order. Leaves go first, the root in the last batch;
    /// the Versions, overrides, closure rows and Nodes come out with <c>DELETE ... RETURNING</c> so the caller discounts exactly what this call
    /// removed (N5). If the root is already gone (another purge finished it) nothing is deleted and <c>RootDeleted</c> is false.
    /// </summary>
    public async Task<PurgeResult> PurgeTrashedSubtreeAsync(NodeId trashRoot, int batch, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(PurgeTrashedSubtreeAsync));
        var root = trashRoot.Value;
        // Another purge of the same root may have finished between the caller reading it and this transaction: nothing is left to delete (the Space is
        // only needed to report what was deleted, and nothing was).
        if (await ReadRootAsync(root, ct) is not { } peek)
            return new PurgeResult(new SpaceId(Guid.Empty), 0, false, [], [], RootGone: true);
        var space = new SpaceId(peek.SpaceId);
        var gone = new PurgeResult(space, 0, false, [], [], RootGone: true);

        Guid[] batchIds;
        if (peek.PurgeStartedAt is null)
        {
            // First batch: lock everything (FOR UPDATE, the only operation that needs it); the root is one of the rows, taken in Id order.
            await LockSubtreeAsync(root, "FOR UPDATE", ct);
            await hook.AfterLockAsync(StorageLockPoints.PurgeBatch, root.ToString("D"), ct);
            if (await ReadRootAsync(root, ct) is not { } locked) return gone;
            EnsureTrashRoot(locked);
            space = new SpaceId(locked.SpaceId);
            if (locked.PurgeStartedAt is null)
            {
                // Closes the door to restore.
                var now = time.GetUtcNow();
                await db.Database.ExecuteSqlAsync($"UPDATE storage.nodes SET \"PurgeStartedAt\" = {now} WHERE \"Id\" = {root}", ct);
            }
            batchIds = await NextBatchAsync(root, batch, ct);
        }
        else
        {
            // Later batches: the root and the rows of this batch, one statement, Id order. The ids were read before the lock: whatever another purge
            // deleted while this one waited is not returned by the locking statement, so only the rows that still exist are deleted (N5).
            var ids = await NextBatchAsync(root, batch, ct);
            var toLock = ids.Append(root).Distinct().OrderBy(i => i.ToString("D"), StringComparer.Ordinal).ToArray();
            var lockedIds = await db.Database.SqlQuery<Guid>($"""
                SELECT n."Id" AS "Value" FROM storage.nodes n WHERE n."Id" = ANY({toLock}) ORDER BY n."Id" FOR UPDATE
                """).ToListAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.PurgeBatch, root.ToString("D"), ct);
            if (await ReadRootAsync(root, ct) is not { } locked) return gone;
            EnsureTrashRoot(locked);
            // The peek was read without locks and the counters are discharged from this Space: take the one of the locked root (12.11).
            space = new SpaceId(locked.SpaceId);
            var still = lockedIds.ToHashSet();
            batchIds = ids.Where(still.Contains).ToArray();
        }

        // Empty because another purge deleted the rows of this batch: the root is still there, the caller asks for the next batch.
        if (batchIds.Length == 0) return new PurgeResult(space, 0, false, [], [], RootGone: false);

        var versions = await DeleteVersionsOfAsync(batchIds, ct);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM storage.node_closure WHERE "DescendantId" = ANY({batchIds}) OR "AncestorId" = ANY({batchIds})
            """, ct);
        var deletedIds = await db.Database.SqlQuery<Guid>($"DELETE FROM storage.nodes WHERE \"Id\" = ANY({batchIds}) RETURNING \"Id\" AS \"Value\"").ToListAsync(ct);
        var rootDeleted = deletedIds.Contains(root);
        return new PurgeResult(space, deletedIds.Count, rootDeleted, versions, deletedIds.Select(i => new NodeId(i)).ToList(), RootGone: rootDeleted);
    }

    /// <summary>
    /// One batch of the deletion of a Space (storage.md 6.12, issue 0068). It takes the advisory lock of the Space (level 1 of 6.4) without the gate of
    /// <see cref="GateSpacesAsync"/>: this is the only writer that may work on a Space that is being deleted. The rows of the batch (leaves first, never the
    /// root of the Space) are locked <c>FOR UPDATE</c> in Id order; only those that still exist afterwards are deleted, and the Versions come out with
    /// <c>DELETE ... RETURNING</c>, so a retention or trash purge that got there first is not counted twice (N5).
    /// </summary>
    public async Task<PurgeResult> PurgeSpaceBatchAsync(SpaceId space, NodeId rootNode, int batch, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(PurgeSpaceBatchAsync));
        var root = rootNode.Value;
        var key = $"storage:space:{space.Value:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        await hook.AfterLockAsync(StorageLockPoints.Tree, space.Value.ToString("D"), ct);

        var candidates = (await db.Database.SqlQuery<Guid>($"""
            SELECT c."DescendantId" AS "Value" FROM storage.node_closure c WHERE c."AncestorId" = {root} AND c."DescendantId" <> {root}
            ORDER BY c."Depth" DESC, c."DescendantId" LIMIT {batch}
            """).ToListAsync(ct)).OrderBy(i => i.ToString("D"), StringComparer.Ordinal).ToArray();
        var lockedIds = await db.Database.SqlQuery<Guid>($"""
            SELECT n."Id" AS "Value" FROM storage.nodes n WHERE n."Id" = ANY({candidates}) ORDER BY n."Id" FOR UPDATE
            """).ToListAsync(ct);
        await hook.AfterLockAsync(StorageLockPoints.PurgeBatch, root.ToString("D"), ct);
        var still = lockedIds.ToHashSet();
        var batchIds = candidates.Where(still.Contains).ToArray();

        IReadOnlyList<PurgedVersion> versions = [];
        List<Guid> deletedIds = [];
        if (batchIds.Length > 0)
        {
            versions = await DeleteVersionsOfAsync(batchIds, ct);
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM storage.node_closure WHERE "DescendantId" = ANY({batchIds}) OR "AncestorId" = ANY({batchIds})
                """, ct);
            deletedIds = await db.Database.SqlQuery<Guid>($"DELETE FROM storage.nodes WHERE \"Id\" = ANY({batchIds}) RETURNING \"Id\" AS \"Value\"").ToListAsync(ct);
        }
        var remaining = await db.Database.SqlQuery<Guid>($"""
            SELECT c."DescendantId" AS "Value" FROM storage.node_closure c WHERE c."AncestorId" = {root} AND c."DescendantId" <> {root} LIMIT 1
            """).ToListAsync(ct);
        return new PurgeResult(space, deletedIds.Count, false, versions, deletedIds.Select(i => new NodeId(i)).ToList(), RootGone: remaining.Count == 0);
    }

    private static void EnsureTrashRoot(NodeRow row)
    {
        if (row.State != NodeState.Trashed || row.TrashRootId != row.Id)
            throw new StorageDomainException(StorageErrorCodes.NotInTrash, "Only a trash root can be purged.");
    }

    private async Task<NodeRow?> ReadRootAsync(Guid root, CancellationToken ct) =>
        (await db.Nodes.FromSql($"SELECT n.*, n.xmin FROM storage.nodes n WHERE n.\"Id\" = {root}").AsNoTracking().ToListAsync(ct)).FirstOrDefault();

    /// <summary>Leaves first: a Node comes after all of its descendants, so a batch never leaves a child without parent. Ids in lock order.</summary>
    private async Task<Guid[]> NextBatchAsync(Guid root, int batch, CancellationToken ct)
    {
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT c."DescendantId" AS "Value" FROM storage.node_closure c WHERE c."AncestorId" = {root}
            ORDER BY c."Depth" DESC, c."DescendantId" LIMIT {batch}
            """).ToListAsync(ct);
        return ids.OrderBy(i => i.ToString("D"), StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Removes the Versions and overrides of the Nodes of a batch and reports what it deleted, with what the events need and the closure is about
    /// to lose: the name of the File, its ancestors (parent first) and whether the Version was the current one.
    /// </summary>
    private async Task<IReadOnlyList<PurgedVersion>> DeleteVersionsOfAsync(Guid[] nodeIds, CancellationToken ct)
    {
        var deleted = await RawSql.QueryAsync(db, """
            DELETE FROM storage.file_versions WHERE "NodeId" = ANY(@ids)
            RETURNING "Id", "NodeId", "BlobHash", "Size", "UploadedByUserId", "IsCurrent"
            """,
            r => (Id: r.GetGuid(0), Node: r.GetGuid(1), Hash: r.GetString(2), Size: r.GetInt64(3), User: r.GetGuid(4), Current: r.GetBoolean(5)), ct, ("ids", nodeIds));
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.node_versioning_overrides WHERE \"NodeId\" = ANY({nodeIds})", ct);
        if (deleted.Count == 0) return [];

        var fileIds = deleted.Select(d => d.Node).Distinct().ToArray();
        var names = (await RawSql.QueryAsync(db, "SELECT \"Id\", \"Name\" FROM storage.nodes WHERE \"Id\" = ANY(@ids)",
            r => (Id: r.GetGuid(0), Name: r.GetString(1)), ct, ("ids", fileIds))).ToDictionary(x => x.Id, x => x.Name);
        var ancestors = (await RawSql.QueryAsync(db, """
            SELECT c."DescendantId", c."AncestorId" FROM storage.node_closure c WHERE c."DescendantId" = ANY(@ids) AND c."Depth" > 0
            ORDER BY c."DescendantId", c."Depth"
            """, r => (File: r.GetGuid(0), Ancestor: r.GetGuid(1)), ct, ("ids", fileIds)))
            .GroupBy(x => x.File).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(x => x.Ancestor).ToList());

        return deleted.Select(d => new PurgedVersion(new FileVersionId(d.Id), new NodeId(d.Node), new BlobHash(d.Hash), d.Size, new UserId(d.User),
            names.GetValueOrDefault(d.Node, ""), ancestors.GetValueOrDefault(d.Node, []), d.Current)).ToList();
    }

    // ---- DeviceRoots ---------------------------------------------------------------------------------------------------------

    public async Task<Node?> FindDeviceRootAsync(SpaceId space, DeviceId device, CancellationToken ct) =>
        (await db.Nodes.AsNoTracking().FirstOrDefaultAsync(
            n => n.SpaceId == space.Value && n.DeviceId == device.Value && n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active, ct))?.ToDomain();

    public async Task<IReadOnlyList<NodeId>> ListDeviceRootIdsAsync(DeviceId device, CancellationToken ct) =>
        (await db.Nodes.AsNoTracking().Where(n => n.DeviceId == device.Value && n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active)
            .OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(ct)).Select(i => new NodeId(i)).ToList();
}
