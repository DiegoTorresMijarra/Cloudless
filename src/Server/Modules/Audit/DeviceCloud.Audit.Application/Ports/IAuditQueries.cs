using DeviceCloud.Audit.Application.Queries;
using DeviceCloud.Audit.Domain;

namespace DeviceCloud.Audit.Application.Ports;

/// <summary>Read side of the audit (authorization.md 8.4). Persistence adapters implement it; only <see cref="QueryAudit"/> calls it.</summary>
public interface IAuditQueries
{
    /// <summary>
    /// Entries that pass <see cref="AuditQuery.Visibility"/> and <see cref="AuditQuery.Filter"/> (both always applied), ordered by
    /// <c>(At, Id)</c> descending, strictly after <see cref="AuditQuery.After"/>, at most <see cref="AuditQuery.Take"/>.
    /// </summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken ct);
}
