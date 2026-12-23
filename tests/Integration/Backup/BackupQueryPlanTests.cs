using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0106 (lesson of 0063): the hash columns are <c>character(64)</c>, so the raw statements cast the parameter to <c>char(64)</c>. With sequential
/// scans disabled, a plan that still has a <c>Seq Scan</c> over a backup table means the statement cannot use its index.
/// </summary>
public sealed class BackupQueryPlanTests(BackupDatabaseFixture fixture) : IClassFixture<BackupDatabaseFixture>
{
    private const string Guid1 = "00000000-0000-0000-0000-000000000001";

    public static IEnumerable<object[]> Statements() =>
    [
        ["find entries by normalized key (FindByKeysAsync)", $"SELECT e.* FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"NormalizedKey\" = ANY(@keys)"],
        ["entries of a run by state", $"SELECT e.* FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"State\" = 'Planned' ORDER BY e.\"Seq\" LIMIT 500"],
        ["accepted deletions of a run after a seq (ListDeletionsAsync)", $"SELECT e.* FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"Seq\" > 0 AND e.\"Kind\" = 'Deletion' AND e.\"State\" = 'Planned' AND e.\"ErrorCode\" IS NULL ORDER BY e.\"Seq\" LIMIT 100"],
        ["pending deletions of a run (CountPendingDeletionsAsync)", $"SELECT count(*) FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"Kind\" = 'Deletion' AND e.\"State\" = 'Planned' AND e.\"ErrorCode\" IS NULL"],
        ["entry by upload id", "SELECT e.* FROM backup.backup_run_entries e WHERE e.\"UploadId\" = @u"],
        ["entries by hash of the run (possession)", $"SELECT 1 FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"Sha256\" = @h::char(64) LIMIT 1"],
        ["totals of a run", $"SELECT count(*), sum(e.\"Size\") FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid"],
        ["active run of a job", $"SELECT r.* FROM backup.backup_runs r WHERE r.\"JobId\" = '{Guid1}'::uuid AND r.\"State\" IN ('Planning','Uploading')"],
        ["runs started by a device since", $"SELECT count(*) FROM backup.backup_runs r WHERE r.\"DeviceId\" = '{Guid1}'::uuid AND r.\"StartedAt\" >= now()"],
        ["runs of a job, newest first (ListByJobAsync)", $"SELECT r.* FROM backup.backup_runs r WHERE r.\"JobId\" = '{Guid1}'::uuid ORDER BY r.\"StartedAt\" DESC, r.\"Id\" DESC LIMIT 51"],
        ["runs of a job after a cursor (ListByJobAsync)", $"SELECT r.* FROM backup.backup_runs r WHERE r.\"JobId\" = '{Guid1}'::uuid AND (r.\"StartedAt\", r.\"Id\") < (now(), '{Guid1}'::uuid) ORDER BY r.\"StartedAt\" DESC, r.\"Id\" DESC LIMIT 51"],
        ["latest run of each job (ListLatestByJobsAsync)", $"SELECT DISTINCT ON (r.\"JobId\") r.*, r.xmin FROM backup.backup_runs r WHERE r.\"JobId\" = ANY(ARRAY['{Guid1}'::uuid]) ORDER BY r.\"JobId\", r.\"StartedAt\" DESC, r.\"Id\" DESC"],
        ["inactive runs", "SELECT r.* FROM backup.backup_runs r WHERE r.\"State\" IN ('Planning','Uploading') AND r.\"LastActivityAt\" < now()"],
        ["pending deletion of a job", $"SELECT p.* FROM backup.pending_deletions p WHERE p.\"JobId\" = '{Guid1}'::uuid AND p.\"State\" = 'Pending'"],
        ["jobs of a device", $"SELECT j.* FROM backup.backup_jobs j WHERE j.\"DeviceId\" = '{Guid1}'::uuid AND j.\"DeletedAt\" IS NULL"],
        ["source name taken in a device root", $"SELECT 1 FROM backup.job_sources s WHERE s.\"DeviceRootNodeId\" = '{Guid1}'::uuid AND s.\"NormalizedName\" = @n AND s.\"Active\""],
        ["sources of the planned deletions (ListDeletionSourcesAsync)", $"SELECT DISTINCT e.\"SourceName\" FROM backup.backup_run_entries e WHERE e.\"RunId\" = '{Guid1}'::uuid AND e.\"Kind\" = 'Deletion' AND e.\"State\" = 'Planned' AND e.\"ErrorCode\" IS NULL"],
        ["deletions of a run seen by later runs (FindSeenByLaterRunsAsync)", $"SELECT d.\"NodeId\" FROM backup.backup_run_entries d WHERE d.\"RunId\" = '{Guid1}'::uuid AND d.\"Kind\" = 'Deletion' AND d.\"NodeId\" = ANY(ARRAY['{Guid1}'::uuid]) AND EXISTS (SELECT 1 FROM backup.backup_run_entries e JOIN backup.backup_runs r ON r.\"Id\" = e.\"RunId\" WHERE r.\"JobId\" = '{Guid1}'::uuid AND r.\"StartedAt\" > now() AND e.\"Kind\" = 'File' AND e.\"NormalizedKey\" = d.\"NormalizedKey\" AND e.\"State\" IN ('Unchanged','Linked','Uploaded'))"],
        ["items of a pending deletion by page (ListItemsAsync)", $"SELECT i.* FROM backup.pending_deletion_items i WHERE i.\"PendingDeletionId\" = '{Guid1}'::uuid ORDER BY i.\"Seq\" OFFSET 10 LIMIT 5"],
        ["expired pending deletions (ListExpiredAsync)", "SELECT p.* FROM backup.pending_deletions p WHERE p.\"State\" = 'Pending' AND p.\"ExpiresAt\" <= now()"],
    ];

    [Theory]
    [MemberData(nameof(Statements))]
    public async Task The_statement_does_not_scan_a_backup_table(string name, string sql)
    {
        await using var db = await fixture.CreateAsync();
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection))
            await off.ExecuteNonQueryAsync();

        await using var command = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql, connection);
        command.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = new[] { "a", "b" } });
        command.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Text) { Value = "upload-1" });
        command.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Text) { Value = "dcim" });
        command.Parameters.Add(new NpgsqlParameter("h", NpgsqlDbType.Text) { Value = new string('a', 64) });
        var plan = (string)(await command.ExecuteScalarAsync())!;

        Assert.False(HasSeqScan(plan), $"{name}: the plan scans the table instead of using an index:\n{plan}");
    }

    private static bool HasSeqScan(string plan)
    {
        var found = false;
        void Walk(JsonElement node)
        {
            if (node.TryGetProperty("Node Type", out var type) && type.GetString() == "Seq Scan"
                && node.TryGetProperty("Relation Name", out var rel) && rel.GetString() is not (null or "__ef_migrations_history"))
                found = true;
            if (node.TryGetProperty("Plans", out var children))
                foreach (var child in children.EnumerateArray())
                    Walk(child);
        }
        using var doc = JsonDocument.Parse(plan);
        Walk(doc.RootElement[0].GetProperty("Plan"));
        return found;
    }
}
