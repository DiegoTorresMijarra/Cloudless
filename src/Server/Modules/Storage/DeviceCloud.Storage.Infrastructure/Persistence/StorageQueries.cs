using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// <see cref="IStorageQueries"/> over PostgreSQL (issue 0049): plain reads without locks, over <c>storage.nodes</c> and <c>storage.node_closure</c>.
/// It depends on no facade of Authorization, so there is no constructor cycle with the service that uses it (authorization.md 3.4).
/// </summary>
internal sealed class StorageQueries(StorageDbContext db) : IStorageQueries
{
    public async Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct)
    {
        var reservations = db.QuotaReservations.AsNoTracking().Where(r => r.State == ReservationState.Active);
        if (spaceId is { } space) reservations = reservations.Where(r => r.SpaceId == space);
        if (userId is { } user) reservations = reservations.Where(r => r.UserId == user);
        var rows = await reservations.Join(db.Spaces.AsNoTracking(), r => r.SpaceId, s => s.Id, (r, s) => new { Reservation = r, SpaceName = s.Name }).ToListAsync(ct);
        return [.. rows.Select(x => new ActiveQuotaReservationDetail(x.Reservation.Id, x.Reservation.HolderKind.ToString(), x.Reservation.HolderId, x.Reservation.SpaceId,
            x.SpaceName, x.Reservation.UserId, x.Reservation.ReservedBytes, x.Reservation.RemainingBytes, x.Reservation.ExpiresAt))];
    }

    public async Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct)
    {
        var row = await db.Nodes.AsNoTracking().Where(n => n.Id == nodeId)
            .Join(db.Spaces.AsNoTracking(), n => n.SpaceId, s => s.Id, (n, s) => new { n.SpaceId, s.OwnerUserId, n.Kind, n.DeviceId, n.State })
            .FirstOrDefaultAsync(ct);
        return row is null
            ? null
            : new NodeLocation(row.SpaceId, row.OwnerUserId, ToContract(row.Kind), row.DeviceId, row.State == NodeState.Trashed ? StorageNodeState.Trashed : StorageNodeState.Active);
    }

    public async Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct) =>
        await db.NodeClosure.AsNoTracking().Where(c => c.DescendantId == nodeId).OrderBy(c => c.Depth).Select(c => c.AncestorId).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IReadOnlyList<Guid>>();
        if (nodeIds.Count == 0) return result;
        // One command: the closure rows of every Node folded into one array per Node (itself first), instead of one row per ancestor.
        // set_config('jit','off',true) is SET LOCAL as a function: unlike the SET LOCAL command it does not warn outside a transaction block, and it
        // lasts until the end of this batch's transaction (the implicit one, so it cannot leak to the pooled connection): the planner overestimates this query and JIT compilation alone cost ~70 ms of ~90 (issue 0094).
        var ids = nodeIds.Distinct().ToArray();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText =
            "SELECT set_config('jit', 'off', true); SELECT i.id, (SELECT array_agg(c.\"AncestorId\" ORDER BY c.\"Depth\") FROM storage.node_closure c WHERE c.\"DescendantId\" = i.id) FROM unnest(@ids) AS i(id)";
        command.Parameters.Add(new Npgsql.NpgsqlParameter<Guid[]>("ids", ids));
        var opened = command.Connection!.State != System.Data.ConnectionState.Open;
        if (opened) await command.Connection.OpenAsync(ct);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct); // the first result is the set_config row
            while (await reader.ReadAsync(ct))
                if (!reader.IsDBNull(1)) result[reader.GetGuid(0)] = reader.GetFieldValue<Guid[]>(1);
        }
        finally
        {
            if (opened) await command.Connection.CloseAsync();
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        if (nodeIds.Count == 0) return new Dictionary<Guid, NodeLocation>();
        var ids = nodeIds.Distinct().ToArray();
        var rows = await db.Nodes.AsNoTracking().Where(n => ids.Contains(n.Id))
            .Join(db.Spaces.AsNoTracking(), n => n.SpaceId, s => s.Id, (n, s) => new { n.Id, n.SpaceId, s.OwnerUserId, n.Kind, n.DeviceId, n.State })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id,
            r => new NodeLocation(r.SpaceId, r.OwnerUserId, ToContract(r.Kind), r.DeviceId, r.State == NodeState.Trashed ? StorageNodeState.Trashed : StorageNodeState.Active));
    }

    public async Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) =>
        await db.NodeClosure.AsNoTracking()
            .Where(c => c.AncestorId == rootId && (cursor == null || c.DescendantId.CompareTo(cursor.Value) > 0))
            .OrderBy(c => c.DescendantId).Select(c => c.DescendantId).Take(limit)
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        if (nodeIds.Count == 0) return new Dictionary<Guid, string>();
        var ids = nodeIds.ToArray();
        return await db.Nodes.AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct)
    {
        if (roots.Count == 0)
            return Task.FromResult(false);
        var ids = roots.ToArray();
        return db.NodeClosure.AsNoTracking().AnyAsync(c => c.DescendantId == nodeId && ids.Contains(c.AncestorId), ct);
    }

    public async Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) =>
        await db.Nodes.AsNoTracking().Where(n => n.DeviceId == deviceId && n.Kind == NodeKind.DeviceRoot && n.State == NodeState.Active)
            .OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(ct);

    public async Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct)
    {
        var user = QuotaScope.User;
        var space = QuotaScope.Space;
        var own = await db.UsageCounters.AsNoTracking().Where(c => c.ScopeType == user && c.ScopeId == userId).Select(c => new { c.UsedBytes, c.ReservedBytes }).FirstOrDefaultAsync(ct);
        var quota = await db.UserQuotas.AsNoTracking().Where(q => q.UserId == userId).Select(q => q.QuotaBytes).FirstOrDefaultAsync(ct);
        var rows = await (
            from s in db.Spaces.AsNoTracking()
            where s.OwnerUserId == userId && s.State == SpaceState.Active
            join c in db.UsageCounters.AsNoTracking().Where(c => c.ScopeType == space) on s.Id equals c.ScopeId into counters
            from c in counters.DefaultIfEmpty()
            orderby s.NormalizedName
            select new { s.Id, s.Name, s.Kind, s.QuotaBytes, Used = (long?)c.UsedBytes, Reserved = (long?)c.ReservedBytes }).ToListAsync(ct);
        return new UserStorageSummary(userId, own?.UsedBytes ?? 0, quota,
            rows.Select(r => new SpaceStorageSummary(r.Id, r.Name, r.Kind.ToString().ToLowerInvariant(), r.Used ?? 0, r.QuotaBytes, r.Reserved ?? 0)).ToList(), own?.ReservedBytes ?? 0);
    }

    public async Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct)
    {
        if (ownerUserIds.Count == 0)
            return [];
        var owners = ownerUserIds.ToArray();
        return await db.Spaces.AsNoTracking().Where(s => s.State == SpaceState.Active && owners.Contains(s.OwnerUserId)).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
    }

    public async Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct)
    {
        var row = await db.Spaces.AsNoTracking().Where(s => s.Id == spaceId).Select(s => new { s.Id, s.OwnerUserId, s.Name, s.RootNodeId, s.State }).FirstOrDefaultAsync(ct);
        return row is null ? null : new StorageSpaceSummary(row.Id, row.OwnerUserId, row.Name, row.RootNodeId, row.State == SpaceState.Deleting ? StorageSpaceState.Deleting : StorageSpaceState.Active);
    }

    private static StorageNodeKind ToContract(NodeKind kind) => kind switch
    {
        NodeKind.Folder => StorageNodeKind.Folder,
        NodeKind.File => StorageNodeKind.File,
        NodeKind.DeviceRoot => StorageNodeKind.DeviceRoot,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) =>
        db.FileVersions.AsNoTracking().Where(v => v.Id == versionId).Select(v => (Guid?)v.NodeId).FirstOrDefaultAsync(ct);
}
