using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

internal sealed class RestoreTreeReads(StorageDbContext db) : IRestoreTreeReads
{
    public async Task<IReadOnlyList<RestoreCandidate>> ListSubtreeAsync(NodeId rootId, int maxDepth, bool includeTrash, RestorePosition? after,
        int take, CancellationToken ct)
    {
        var root = rootId.Value;
        var query =
            from c in db.NodeClosure.AsNoTracking()
            join n in db.Nodes.AsNoTracking() on c.DescendantId equals n.Id
            where c.AncestorId == root && c.Depth >= 1 && c.Depth <= maxDepth
            select new { Node = n, c.Depth };
        if (!includeTrash)
            query = query.Where(x => x.Node.State == NodeState.Active);
        if (after is not null)
            query = query.Where(x => EF.Functions.GreaterThan(
                ValueTuple.Create(x.Depth, x.Node.ParentId!.Value, x.Node.NormalizedName, x.Node.Id),
                ValueTuple.Create(after.Depth, after.ParentId, after.NormalizedName, after.Id)));

        var rows = await query
            .OrderBy(x => x.Depth).ThenBy(x => x.Node.ParentId).ThenBy(x => x.Node.NormalizedName).ThenBy(x => x.Node.Id)
            .Take(take)
            .ToListAsync(ct);
        return rows.Select(x => new RestoreCandidate(x.Node.ToDomain(), x.Depth)).ToList();
    }

    public async Task<IReadOnlyList<Node>> ListAncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<NodeId> nodeIds, CancellationToken ct)
    {
        if (nodeIds.Count == 0)
            return [];
        var root = rootId.Value;
        var ids = nodeIds.Select(i => i.Value).ToArray();
        var rows = await db.Nodes.AsNoTracking()
            .Where(n => db.NodeClosure.Any(c => c.AncestorId == n.Id && c.Depth >= 1 && ids.Contains(c.DescendantId))
                && db.NodeClosure.Any(c => c.AncestorId == root && c.DescendantId == n.Id))
            .ToListAsync(ct);
        return rows.Select(r => r.ToDomain()).ToList();
    }

    public async Task<IReadOnlyList<Node>> FindChildrenAsync(NodeId parentId, string normalizedName, bool includeTrash, CancellationToken ct)
    {
        var parent = parentId.Value;
        var query = db.Nodes.AsNoTracking().Where(n => n.ParentId == parent && n.NormalizedName == normalizedName);
        if (!includeTrash)
            query = query.Where(n => n.State == NodeState.Active);
        var rows = await query.OrderBy(n => n.State != NodeState.Active).ThenByDescending(n => n.TrashedAt).ThenBy(n => n.Id).ToListAsync(ct);
        return rows.Select(r => r.ToDomain()).ToList();
    }

    public async Task<IReadOnlyList<FileVersion>> ListVersionsManyAsync(IReadOnlyCollection<NodeId> fileIds, CancellationToken ct)
    {
        if (fileIds.Count == 0)
            return [];
        var ids = fileIds.Select(i => i.Value).ToArray();
        var rows = await db.FileVersions.AsNoTracking().Where(v => ids.Contains(v.NodeId)).ToListAsync(ct);
        return rows.Select(r => r.ToDomain()).ToList();
    }
}
