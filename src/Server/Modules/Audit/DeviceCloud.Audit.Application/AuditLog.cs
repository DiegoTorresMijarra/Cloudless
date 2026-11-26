using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Audit.Application;

/// <summary>
/// Minimal <see cref="IAuditLog"/> core (issue 0020): validates, maps and appends. Storage failures propagate from
/// this class; the Infrastructure wrapper that the Host registers turns them into a structured log (local decision).
/// </summary>
public sealed class AuditLog(IAuditEntryStore store) : IAuditLog
{
    public const int MaxActionLength = 128;

    public async Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        Validate(record);
        await store.AppendAsync(AuditEntryMapper.ToEntry(record, Guid.CreateVersion7()), ct);
    }

    private static void Validate(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Principal is null) throw new InvalidAuditRecordException("Audit record without principal.");
        if (string.IsNullOrWhiteSpace(record.Action) || record.Action.Length > MaxActionLength)
            throw new InvalidAuditRecordException($"Audit action must be 1..{MaxActionLength} characters.");
        if (record.Details is null) throw new InvalidAuditRecordException("Audit Details must not be null (use an empty dictionary).");
        AuditDetailsSanitizer.EnsureNoSecrets(record.Details);
    }
}
