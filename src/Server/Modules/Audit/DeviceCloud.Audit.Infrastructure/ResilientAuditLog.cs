using DeviceCloud.Audit.Contracts;
using Microsoft.Extensions.Logging;

namespace DeviceCloud.Audit.Infrastructure;

/// <summary>
/// The <see cref="IAuditLog"/> the Host exposes (identity.md 7.2, local decision; E3 may add an outbox): a storage failure
/// never undoes the business operation that already committed. It is logged as an error naming the lost action and the
/// outcome, never the details. Programming errors (<see cref="InvalidAuditRecordException"/>) and cancellation propagate.
/// </summary>
internal sealed class ResilientAuditLog(IAuditLog inner, ILogger<ResilientAuditLog> logger) : IAuditLog
{
    public async Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        try
        {
            await inner.RecordAsync(record, ct);
        }
        catch (InvalidAuditRecordException)
        {
            throw;
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError(e,
                "Audit entry lost: {Action} ({Outcome}, principal {PrincipalType}, at {At}); the business operation was not undone",
                record.Action, record.Outcome, record.Principal.Type, record.At);
        }
    }
}
