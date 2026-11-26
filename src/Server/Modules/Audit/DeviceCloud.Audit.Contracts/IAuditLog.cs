namespace DeviceCloud.Audit.Contracts;

/// <summary>
/// Insert-only port of the Audit module (identity.md 3.3). It has no read, update or delete operation on purpose:
/// querying belongs to E3 and entries are never modified.
/// </summary>
public interface IAuditLog
{
    /// <summary>
    /// Appends one entry. Throws <see cref="InvalidAuditRecordException"/> (a programming error) when the record is
    /// malformed or its <c>Details</c> carry a secret-looking key; nothing is written then. A storage failure never
    /// reaches the caller of the shipped implementation: it is logged with the lost action.
    /// </summary>
    Task RecordAsync(AuditRecord record, CancellationToken ct);
}
