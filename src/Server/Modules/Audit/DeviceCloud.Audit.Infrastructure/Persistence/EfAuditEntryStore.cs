using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>
/// Appends each entry with its own context and connection, so it is a transaction apart from the caller's use case.
/// An aggregable entry is one atomic <c>INSERT … ON CONFLICT (AggregationKey, WindowStart) DO UPDATE</c>: the first one in a window
/// inserts, the following ones raise the repeat counter and <c>LastAt</c> (authorization.md 8.3); concurrent writers cannot lose a repeat.
/// </summary>
internal sealed class EfAuditEntryStore(IDbContextFactory<AuditDbContext> contexts) : IAuditEntryStore
{
    private const string Upsert = """
        INSERT INTO audit.audit_entries AS a
            ("Id", "At", "PrincipalType", "PrincipalId", "Action", "NodeId", "Details", "Outcome", "TargetId", "SourceAddress",
             "SpaceId", "PrincipalUserId", "AggregationKey", "WindowStart", "RepeatCount", "LastAt")
        VALUES (@id, @at, @principalType, @principalId, @action, @nodeId, @details, @outcome, @targetId, @sourceAddress,
                @spaceId, @principalUserId, @key, @windowStart, 1, @lastAt)
        ON CONFLICT ("AggregationKey", "WindowStart") WHERE "AggregationKey" IS NOT NULL
        DO UPDATE SET "RepeatCount" = a."RepeatCount" + 1,
                      "LastAt" = GREATEST(a."LastAt", EXCLUDED."LastAt"),
                      "Details" = CASE WHEN @sumsCounters THEN
                          jsonb_set(
                              jsonb_set(a."Details", ARRAY['data','count'],
                                  to_jsonb(((a."Details" #>> ARRAY['data','count'])::bigint + (EXCLUDED."Details" #>> ARRAY['data','count'])::bigint)::text)),
                              ARRAY['data','bytes'],
                              to_jsonb(((a."Details" #>> ARRAY['data','bytes'])::bigint + (EXCLUDED."Details" #>> ARRAY['data','bytes'])::bigint)::text))
                          ELSE a."Details" END
        """;

    public async Task AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (entry.AggregationKey is null)
        {
            db.Entries.Add(entry);
            await db.SaveChangesAsync(ct);
            return;
        }

        await db.Database.ExecuteSqlRawAsync(Upsert,
        [
            Parameter("id", NpgsqlDbType.Uuid, entry.Id),
            Parameter("at", NpgsqlDbType.TimestampTz, entry.At),
            Parameter("principalType", NpgsqlDbType.Varchar, entry.PrincipalType),
            Parameter("principalId", NpgsqlDbType.Uuid, entry.PrincipalId),
            Parameter("action", NpgsqlDbType.Varchar, entry.Action),
            Parameter("nodeId", NpgsqlDbType.Uuid, entry.NodeId),
            Parameter("details", NpgsqlDbType.Jsonb, entry.DetailsJson),
            Parameter("outcome", NpgsqlDbType.Varchar, entry.Outcome),
            Parameter("targetId", NpgsqlDbType.Uuid, entry.TargetId),
            Parameter("sourceAddress", NpgsqlDbType.Varchar, entry.SourceAddress),
            Parameter("spaceId", NpgsqlDbType.Uuid, entry.SpaceId),
            Parameter("principalUserId", NpgsqlDbType.Uuid, entry.PrincipalUserId),
            Parameter("key", NpgsqlDbType.Varchar, entry.AggregationKey),
            Parameter("windowStart", NpgsqlDbType.TimestampTz, entry.WindowStart),
            Parameter("lastAt", NpgsqlDbType.TimestampTz, entry.LastAt),
            Parameter("sumsCounters", NpgsqlDbType.Boolean, AuditAggregation.SumsCounters(entry.Action)),
        ], ct);
    }

    private static NpgsqlParameter Parameter(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };
}
