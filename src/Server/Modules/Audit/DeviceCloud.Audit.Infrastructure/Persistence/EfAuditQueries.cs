using System.Text;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL implementation of <see cref="IAuditQueries"/> (issue 0090). One parameterised statement per query: filters, visibility and the
/// keyset cursor <c>(At, Id)</c> are conditions of the same <c>WHERE</c>, so a filter can only narrow what the visibility allows.
/// Order is <c>At DESC, Id DESC</c>: an aggregated entry changes <c>LastAt</c> and <c>RepeatCount</c> but never <c>At</c>, so pages do not shift.
/// </summary>
public sealed class EfAuditQueries : IAuditQueries
{
    private readonly IDbContextFactory<AuditDbContext> contexts;

    public EfAuditQueries(IDbContextFactory<AuditDbContext> contexts) => this.contexts = contexts;

    /// <summary>The statement and its parameters for a query; public so the plan test reads the very SQL the adapter sends.</summary>
    public static (string Sql, List<NpgsqlParameter> Parameters) BuildSql(AuditQuery query)
    {
        var where = new List<string>();
        var parameters = new List<NpgsqlParameter>();
        var f = query.Filter;

        void Add(string name, NpgsqlDbType type, object value) => parameters.Add(new NpgsqlParameter(name, type) { Value = value });

        if (f.From is { } from)
        {
            where.Add("\"At\" >= @from");
            Add("from", NpgsqlDbType.TimestampTz, from.ToUniversalTime());
        }
        if (f.To is { } to)
        {
            where.Add("\"At\" <= @to");
            Add("to", NpgsqlDbType.TimestampTz, to.ToUniversalTime());
        }
        if (f.Action is { } action)
        {
            where.Add(f.ActionIsPrefix ? "starts_with(\"Action\", @action)" : "\"Action\" = @action");
            Add("action", NpgsqlDbType.Text, action);
        }
        if (f.PrincipalType is { } principalType)
        {
            where.Add("\"PrincipalType\" = @ptype");
            Add("ptype", NpgsqlDbType.Text, principalType);
        }
        if (f.PrincipalId is { } principalId)
        {
            // The principal itself, the user a Token or Device acts for, or (anonymous entries such as identity.login.failed) the user it names.
            where.Add("(\"PrincipalId\" = @pid OR \"PrincipalUserId\" = @pid OR (\"PrincipalType\" = 'Anonymous' AND \"TargetId\" = @pid))");
            Add("pid", NpgsqlDbType.Uuid, principalId);
        }
        if (f.NodeId is { } nodeId)
        {
            where.Add("\"NodeId\" = @node");
            Add("node", NpgsqlDbType.Uuid, nodeId);
        }
        if (f.ApprovalId is { } approvalId)
        {
            where.Add("(\"Details\"->'data'->>'approvalId') = @approval");
            Add("approval", NpgsqlDbType.Text, approvalId.ToString());
        }
        if (f.SpaceId is { } spaceId)
        {
            where.Add("\"SpaceId\" = @space");
            Add("space", NpgsqlDbType.Uuid, spaceId);
        }
        if (f.TargetId is { } targetId)
        {
            where.Add("\"TargetId\" = @target");
            Add("target", NpgsqlDbType.Uuid, targetId);
        }
        if (f.Outcome is { } outcome)
        {
            where.Add("\"Outcome\" = @outcome");
            Add("outcome", NpgsqlDbType.Text, outcome);
        }
        if (query.TargetIds is { } targets)
        {
            where.Add("\"TargetId\" = ANY(@targets)");
            Add("targets", NpgsqlDbType.Array | NpgsqlDbType.Uuid, targets.ToArray());
        }
        if (!query.Visibility.Unrestricted)
        {
            where.Add("(\"SpaceId\" = ANY(@vspaces) OR \"PrincipalUserId\" = ANY(@vusers) OR \"TargetId\" = ANY(@vusers))");
            Add("vspaces", NpgsqlDbType.Array | NpgsqlDbType.Uuid, query.Visibility.SpaceIds.ToArray());
            Add("vusers", NpgsqlDbType.Array | NpgsqlDbType.Uuid, query.Visibility.UserIds.ToArray());
        }
        if (query.After is { } after)
        {
            where.Add("(\"At\", \"Id\") < (@afterAt, @afterId)");
            Add("afterAt", NpgsqlDbType.TimestampTz, after.At.ToUniversalTime());
            Add("afterId", NpgsqlDbType.Uuid, after.Id);
        }

        var sql = new StringBuilder("SELECT * FROM audit.audit_entries");
        if (where.Count > 0)
            sql.Append(" WHERE ").AppendJoin(" AND ", where);
        sql.Append(" ORDER BY \"At\" DESC, \"Id\" DESC LIMIT @take");
        Add("take", NpgsqlDbType.Integer, query.Take);
        return (sql.ToString(), parameters);
    }

    public async Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken ct)
    {
        var (sql, parameters) = BuildSql(query);
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Entries.FromSqlRaw(sql, parameters.Cast<object>().ToArray()).AsNoTracking().ToListAsync(ct);
    }
}
