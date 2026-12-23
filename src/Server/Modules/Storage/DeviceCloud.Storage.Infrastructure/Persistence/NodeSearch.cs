using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

internal sealed class NodeSearch(StorageDbContext db) : INodeSearch
{
    public async Task<Page<NodeSearchHit>> SearchAsync(NodeId rootId, string containsPattern, string? position, int take, CancellationToken ct)
    {
        var parameters = new List<object>
        {
            new NpgsqlParameter("root", rootId.Value), new NpgsqlParameter("pattern", containsPattern), new NpgsqlParameter("take", take + 1),
        };
        if (position is not null)
        {
            // The position is the one of INodeSearch.PositionOf, and comes from a cursor that was protected by the server.
            parameters.Add(new NpgsqlParameter("afterName", position[32..]));
            parameters.Add(new NpgsqlParameter("afterId", Guid.ParseExact(position[..32], "N")));
        }

        var rows = await db.Nodes.FromSqlRaw(NodeSearchSql.Descendants(position is not null), [.. parameters]).AsNoTracking().ToListAsync(ct);
        var hits = rows.Take(take)
            .Select(r => new NodeSearchHit(new NodeId(r.Id), r.Kind, NodeName.Create(r.Name), r.ParentId is { } p ? new NodeId(p) : null))
            .ToList();
        return new Page<NodeSearchHit>(hits, rows.Count > take ? INodeSearch.PositionOf(hits[^1]) : null);
    }

    public async Task<IReadOnlyList<SearchAncestor>> AncestorsWithinAsync(NodeId rootId, IReadOnlyCollection<Guid> nodeIds, CancellationToken ct)
    {
        var root = rootId.Value;
        return await (
            from closure in db.NodeClosure.AsNoTracking()
            join node in db.Nodes on closure.AncestorId equals node.Id
            where nodeIds.Contains(closure.DescendantId) && closure.Depth > 0
                && db.NodeClosure.Any(r => r.AncestorId == root && r.DescendantId == closure.AncestorId)
            select new SearchAncestor(closure.DescendantId, closure.AncestorId, node.Name, closure.Depth)).ToListAsync(ct);
    }
}
