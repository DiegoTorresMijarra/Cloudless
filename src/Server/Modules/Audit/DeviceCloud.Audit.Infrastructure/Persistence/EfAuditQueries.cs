using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>PostgreSQL implementation of <see cref="IAuditQueries"/> (issue 0090). Skeleton: filled in after the tests.</summary>
public sealed class EfAuditQueries : IAuditQueries
{
    private readonly IDbContextFactory<AuditDbContext> contexts;

    public EfAuditQueries(IDbContextFactory<AuditDbContext> contexts) => this.contexts = contexts;

    /// <summary>The statement and its parameters for a query; public so the plan test reads the very SQL the adapter sends.</summary>
    public static (string Sql, List<NpgsqlParameter> Parameters) BuildSql(AuditQuery query) => ("SELECT 1", []);

    public Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AuditEntry>>(contexts is null ? [] : []);
}
