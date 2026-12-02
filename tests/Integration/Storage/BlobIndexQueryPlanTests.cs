using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Review of 0063: the hash column is <c>character(64)</c> and the application sends it as <c>text</c>. PostgreSQL then compares as <c>text</c> and the
/// primary-key index stops being usable (a <c>Filter</c> over a scan instead of an <c>Index Cond</c>), which makes a keyset page cost the whole table.
/// The plan is read with sequential scans disabled: if the plan still has a <c>Seq Scan</c> of <c>blobs</c>, the query cannot use the index.
/// The statements are the ones the code sends (text parameters, as Npgsql does for a <c>string</c>).
/// </summary>
public sealed class BlobIndexQueryPlanTests(StorageDatabaseFixture fixture) : IClassFixture<StorageDatabaseFixture>
{
    public static IEnumerable<object[]> Statements() =>
    [
        ["lock one row (LockRowAsync)", "SELECT * FROM storage.blobs WHERE \"Hash\" = @h::char(64) FOR UPDATE", true],
        ["mark batch (MarkAsync)", "SELECT \"Hash\", \"RefCount\", \"OrphanedAt\" FROM storage.blobs WHERE \"State\" = 'Present' AND \"Hash\" > @h::char(64) ORDER BY \"Hash\" LIMIT 500 FOR UPDATE", true],
        ["sweep page", "SELECT \"Hash\" FROM storage.blobs WHERE \"State\" = 'Present' AND \"OrphanedAt\" <= now() AND \"Hash\" > @h::char(64) ORDER BY \"Hash\" LIMIT 500", false],
        ["stalled page", "SELECT \"Hash\" FROM storage.blobs WHERE \"State\" = 'Deleting' AND \"DeletingSince\" <= now() AND \"Hash\" > @h::char(64) ORDER BY \"Hash\" LIMIT 500", false],
        ["abandoned page", "SELECT \"Hash\" FROM storage.blobs WHERE \"State\" = 'Pending' AND \"ReservedAt\" <= now() AND \"Hash\" > @h::char(64) ORDER BY \"Hash\" LIMIT 500", false],
        ["stray page", "SELECT \"Hash\" FROM storage.stray_objects WHERE \"FirstSeenAt\" <= now() AND \"Hash\" > @h::char(64) ORDER BY \"Hash\" LIMIT 500", true],
        ["update one row (reference, mark, confirm)", "UPDATE storage.blobs SET \"OrphanedAt\" = NULL WHERE \"Hash\" = @h::char(64)", true],
        ["delete one row (CompleteDeleteAsync)", "DELETE FROM storage.blobs WHERE \"Hash\" = @h::char(64) AND \"State\" = 'Deleting'", false],
        ["stray row lock (TryClaimStrayAsync)", "SELECT \"FirstSeenAt\" FROM storage.stray_objects WHERE \"Hash\" = @h::char(64) FOR UPDATE", true],
        ["count references of one hash", "SELECT count(*) FROM storage.file_versions WHERE \"BlobHash\" = ANY(@hs::char(64)[]) GROUP BY \"BlobHash\"", true],
    ];

    [Theory]
    [MemberData(nameof(Statements))]
    public async Task The_statement_reads_the_hash_column_through_its_index(string name, string sql, bool hashIndexCond)
    {
        await using var db = await fixture.CreateAsync();
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
            await off.ExecuteNonQueryAsync();

        await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql, connection);
        command.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = new string('a', 64) });
        command.Parameters.Add(new NpgsqlParameter("hs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = new[] { new string('a', 64), new string('b', 64) } });
        var plan = (string)(await command.ExecuteScalarAsync())!;

        var (seqScan, conditions) = Read(plan);
        Assert.False(seqScan, $"{name}: the plan scans the table instead of using the index:\n{plan}");
        // A comparison with text turns the condition into a Filter over the scan of another index: the hash must be in an Index Cond.
        if (hashIndexCond)
            Assert.True(conditions.Any(c => c.Contains("Hash\"", StringComparison.Ordinal)), $"{name}: no Index Cond on the hash:\n{plan}");
    }

    private static (bool SeqScan, List<string> IndexConditions) Read(string plan)
    {
        var found = false;
        var conditions = new List<string>();
        void Walk(JsonElement node)
        {
            if (node.TryGetProperty("Index Cond", out var cond))
                conditions.Add(cond.GetString()!);
            if (node.TryGetProperty("Node Type", out var type) && type.GetString() == "Seq Scan"
                && node.TryGetProperty("Relation Name", out var rel) && rel.GetString() is "blobs" or "stray_objects" or "file_versions")
                found = true;
            if (node.TryGetProperty("Plans", out var children))
                foreach (var child in children.EnumerateArray())
                    Walk(child);
        }
        using var doc = JsonDocument.Parse(plan);
        foreach (var root in doc.RootElement.EnumerateArray())
            Walk(root.GetProperty("Plan"));
        return (found, conditions);
    }
}
