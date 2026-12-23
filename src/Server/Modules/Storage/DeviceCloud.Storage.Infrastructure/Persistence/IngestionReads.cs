using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// Reads of the ingestion side (issue 0103): the lookup of many paths, the possession proof of a link and the count of active Files. None takes a
/// lock: they answer from a consistent statement and the caller treats them as a hint (the write that follows rechecks under its own locks).
/// </summary>
internal sealed class IngestionReads(StorageDbContext db) : IIngestionReads
{
    // One statement for every path: the input is flattened into (path index, position, name) and walked level by level from the base Node, so the cost
    // is the number of names asked for, not one round trip per path. Only Active Nodes are followed: the unique index of active names makes each step
    // match at most one row.
    private const string ResolveSql = """
        WITH RECURSIVE input AS (
            SELECT p.idx, p.pos, p.seg, max(p.pos) OVER (PARTITION BY p.idx) AS len
            FROM unnest(@idx, @pos, @seg) AS p(idx, pos, seg)
        ), walk AS (
            SELECT i.idx, i.len, 1 AS pos, n."Id" AS node_id
            FROM input i
            JOIN storage.nodes n ON n."ParentId" = @base AND n."NormalizedName" = i.seg AND n."State" = 'Active'
            WHERE i.pos = 1
            UNION ALL
            SELECT w.idx, w.len, w.pos + 1, n."Id"
            FROM walk w
            JOIN input i ON i.idx = w.idx AND i.pos = w.pos + 1
            JOIN storage.nodes n ON n."ParentId" = w.node_id AND n."NormalizedName" = i.seg AND n."State" = 'Active'
        )
        SELECT w.idx, n."Id", n."Kind",
               v."Id", v."BlobHash", v."Size", v."SourceMTime", v."UploadedAt", v."UploadedByType", v."UploadedById", v."UploadedByUserId",
               v."DeviceId", v."SupersededAt", v."RestoredFromVersionId"
        FROM walk w
        JOIN storage.nodes n ON n."Id" = w.node_id
        LEFT JOIN storage.file_versions v ON v."NodeId" = n."Id" AND v."IsCurrent"
        ORDER BY w.idx, w.pos
        """;

    public async Task<IReadOnlyList<PathMatch?>> ResolveActivePathsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct)
    {
        var chains = await ResolveActivePathChainsAsync(baseNode, normalizedPaths, ct);
        return chains.Select((chain, i) => chain.Count > 0 && chain.Count == normalizedPaths[i].Count ? chain[^1] : null).ToList();
    }

    public async Task<IReadOnlyList<IReadOnlyList<PathMatch>>> ResolveActivePathChainsAsync(NodeId baseNode, IReadOnlyList<IReadOnlyList<string>> normalizedPaths, CancellationToken ct)
    {
        var result = Enumerable.Range(0, normalizedPaths.Count).Select(_ => new List<PathMatch>()).ToList();
        var idx = new List<int>();
        var pos = new List<int>();
        var seg = new List<string>();
        for (var i = 0; i < normalizedPaths.Count; i++)
            for (var p = 0; p < normalizedPaths[i].Count; p++)
            {
                idx.Add(i);
                pos.Add(p + 1);
                seg.Add(normalizedPaths[i][p]);
            }
        if (idx.Count == 0)
            return result;

        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = ResolveSql;
        command.Parameters.Add(new NpgsqlParameter("idx", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = idx.ToArray() });
        command.Parameters.Add(new NpgsqlParameter("pos", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = pos.ToArray() });
        command.Parameters.Add(new NpgsqlParameter("seg", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = seg.ToArray() });
        command.Parameters.Add(new NpgsqlParameter("base", NpgsqlDbType.Uuid) { Value = baseNode.Value });
        var opened = command.Connection!.State != System.Data.ConnectionState.Open;
        if (opened) await command.Connection.OpenAsync(ct);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var nodeId = new NodeId(reader.GetGuid(1));
                var kind = Enum.Parse<NodeKind>(reader.GetString(2));
                FileVersion? current = null;
                if (!reader.IsDBNull(3))
                    current = new FileVersion(new FileVersionId(reader.GetGuid(3)), nodeId, new BlobHash(reader.GetString(4)), reader.GetInt64(5),
                        reader.GetFieldValue<DateTimeOffset>(6), reader.GetFieldValue<DateTimeOffset>(7),
                        new PrincipalRef(Enum.Parse<PrincipalType>(reader.GetString(8)), reader.GetGuid(9), new UserId(reader.GetGuid(10))),
                        reader.IsDBNull(11) ? null : new DeviceId(reader.GetGuid(11)), true,
                        reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
                        reader.IsDBNull(13) ? null : new FileVersionId(reader.GetGuid(13)));
                result[reader.GetInt32(0)].Add(new PathMatch(nodeId, kind, current));
            }
        }
        finally
        {
            if (opened) await command.Connection.CloseAsync();
        }
        return result;
    }

    // The hash is char(64): the cast keeps the comparison on the column type so IX_file_versions_BlobHash_UploadedByUserId is usable.
    public async Task<bool> HasVersionUploadedByAsync(BlobHash hash, UserId user, CancellationToken ct) =>
        await db.Database.SqlQuery<int>(
            $"SELECT 1 AS \"Value\" FROM storage.file_versions WHERE \"BlobHash\" = {hash.Value}::char(64) AND \"UploadedByUserId\" = {user.Value} LIMIT 1").AnyAsync(ct);

    public async Task<long> CountActiveFilesUnderAsync(NodeId node, CancellationToken ct) =>
        await db.Database.SqlQuery<long>(
            $"""
            SELECT count(*) AS "Value"
            FROM storage.node_closure c
            JOIN storage.nodes n ON n."Id" = c."DescendantId"
            WHERE c."AncestorId" = {node.Value} AND c."Depth" > 0 AND n."Kind" = 'File' AND n."State" = 'Active'
            """).SingleAsync(ct);
}
