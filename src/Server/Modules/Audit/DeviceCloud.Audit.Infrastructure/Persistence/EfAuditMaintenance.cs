using DeviceCloud.Audit.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>
/// Batch delete of expired entries (authorization.md 8.5). An entry expires when its <c>LastAt</c> (the last repetition of an aggregated entry)
/// is older than the cutoff. Since <c>At &lt;= LastAt</c>, the extra <c>At</c> condition changes nothing and lets the index on <c>At</c> prune the scan.
/// </summary>
internal sealed class EfAuditMaintenance(IDbContextFactory<AuditDbContext> contexts) : IAuditMaintenance
{
    private const string DeleteBatch = """
        DELETE FROM audit.audit_entries
        WHERE "Id" IN (
            SELECT "Id" FROM audit.audit_entries
            WHERE "At" < @cutoff AND "LastAt" < @cutoff
            LIMIT @batchSize)
        """;

    public async Task<int> DeleteExpiredBatchAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Database.ExecuteSqlRawAsync(DeleteBatch,
        [
            new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = cutoff.UtcDateTime },
            new NpgsqlParameter("batchSize", NpgsqlDbType.Integer) { Value = batchSize },
        ], ct);
    }
}
