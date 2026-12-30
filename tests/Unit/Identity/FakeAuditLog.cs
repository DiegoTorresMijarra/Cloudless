using DeviceCloud.Audit.Contracts;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Captures the audit records a use case emits (the shipped log needs PostgreSQL).</summary>
internal sealed class FakeAuditLog : IAuditLog
{
    public List<AuditRecord> Records { get; } = [];

    public Task RecordAsync(AuditRecord record, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); // like the real adapter: nothing is written with a cancelled token
        Records.Add(record);
        return Task.CompletedTask;
    }
}
