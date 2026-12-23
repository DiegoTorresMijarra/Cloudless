using Npgsql;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// The harness of issue 0178: it moves a subtree to another Space with direct SQL, without taking any tree lock, to force the interleaving
/// that the real move between Spaces (0143) will not allow. It keeps the closure and the <c>Space</c> usage counters consistent.
/// </summary>
internal static class TreeMoveHarness
{
    /// <summary>Hangs <paramref name="node"/> and everything below it from <paramref name="newParent"/>, which belongs to <paramref name="space"/>.</summary>
    public static async Task MoveAsync(string connectionString, Guid node, Guid newParent, Guid space)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        async Task RunAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("node", node);
            command.Parameters.AddWithValue("parent", newParent);
            command.Parameters.AddWithValue("space", space);
            command.CommandTimeout = 20;
            await command.ExecuteNonQueryAsync();
        }

        // Bytes of the Versions of the subtree: discharged from the old Space, charged to the new one.
        const string bytes = """
            SELECT n."SpaceId" AS old, sum(v."Size")::bigint AS total
            FROM storage.node_closure c
            JOIN storage.nodes n ON n."Id" = c."DescendantId"
            JOIN storage.file_versions v ON v."NodeId" = n."Id"
            WHERE c."AncestorId" = @node AND n."SpaceId" <> @space
            GROUP BY n."SpaceId"
            """;
        await RunAsync($"""
            WITH moved AS ({bytes}),
            discharged AS (
                UPDATE storage.usage_counters u SET "UsedBytes" = u."UsedBytes" - moved.total
                FROM moved WHERE u."ScopeType" = 'Space' AND u."ScopeId" = moved.old RETURNING 1)
            INSERT INTO storage.usage_counters ("ScopeType", "ScopeId", "UsedBytes", "ReservedBytes")
            SELECT 'Space', @space, total, 0 FROM moved
            ON CONFLICT ("ScopeType", "ScopeId") DO UPDATE SET "UsedBytes" = storage.usage_counters."UsedBytes" + excluded."UsedBytes"
            """);
        await RunAsync("""
            UPDATE storage.nodes SET "SpaceId" = @space
            WHERE "Id" IN (SELECT "DescendantId" FROM storage.node_closure WHERE "AncestorId" = @node)
            """);
        await RunAsync("""UPDATE storage.nodes SET "ParentId" = @parent WHERE "Id" = @node""");
        await RunAsync("""
            DELETE FROM storage.node_closure c
            USING storage.node_closure s, storage.node_closure a
            WHERE s."AncestorId" = @node AND c."DescendantId" = s."DescendantId"
              AND a."DescendantId" = @node AND a."AncestorId" <> @node AND c."AncestorId" = a."AncestorId"
            """);
        await RunAsync("""
            INSERT INTO storage.node_closure ("AncestorId", "DescendantId", "Depth")
            SELECT p."AncestorId", s."DescendantId", p."Depth" + s."Depth" + 1
            FROM storage.node_closure p CROSS JOIN storage.node_closure s
            WHERE p."DescendantId" = @parent AND s."AncestorId" = @node
            """);
        await transaction.CommitAsync();
    }
}
