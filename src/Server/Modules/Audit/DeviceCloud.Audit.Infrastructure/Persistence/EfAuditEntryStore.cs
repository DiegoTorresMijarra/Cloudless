using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Audit.Infrastructure.Persistence;

/// <summary>Appends each entry with its own context and connection, so it is a transaction apart from the caller's use case.</summary>
internal sealed class EfAuditEntryStore(IDbContextFactory<AuditDbContext> contexts) : IAuditEntryStore
{
    public async Task AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.Entries.Add(entry);
        await db.SaveChangesAsync(ct);
    }
}
