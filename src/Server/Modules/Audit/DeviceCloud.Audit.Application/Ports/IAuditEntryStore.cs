using DeviceCloud.Audit.Domain;

namespace DeviceCloud.Audit.Application.Ports;

/// <summary>Outbound port: append-only storage of audit entries. Written in its own transaction, never the caller's.</summary>
public interface IAuditEntryStore
{
    Task AppendAsync(AuditEntry entry, CancellationToken ct);
}
