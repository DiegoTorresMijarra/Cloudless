using DeviceCloud.Ingest.Application.Maintenance;
using DeviceCloud.Ingest.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Ingest.Infrastructure;

/// <summary>Records of the maintenance passes (<c>ingest_maintenance_runs</c>). Each call saves on its own: the work of a pass never shares a transaction with its record.</summary>
internal sealed class IngestMaintenanceRuns(IngestDbContext db) : IIngestMaintenanceRuns
{
    public async Task<Guid> BeginAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct)
    {
        var record = new IngestMaintenanceRun { Id = Guid.NewGuid(), Kind = kind, StartedAt = now, Status = MaintenanceStatus.Running };
        db.MaintenanceRuns.Add(record);
        await db.SaveChangesAsync(ct);
        return record.Id;
    }

    public async Task EndAsync(Guid id, string status, string stats, DateTimeOffset now, CancellationToken ct) =>
        await db.MaintenanceRuns.Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.Stats, stats).SetProperty(r => r.FinishedAt, now), ct);

    /// <summary>The caller holds the lock of the kind, so any record still Running is the leftover of a process that died: it is closed as Failed.</summary>
    public async Task<int> CloseOrphansAsync(IngestMaintenanceKind kind, DateTimeOffset now, CancellationToken ct) =>
        await db.MaintenanceRuns.Where(r => r.Kind == kind && r.Status == MaintenanceStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, MaintenanceStatus.Failed)
                .SetProperty(r => r.Stats, "{\"errorCode\":\"maintenance_interrupted\"}").SetProperty(r => r.FinishedAt, now), ct);

    public async Task<IReadOnlyList<IngestMaintenanceRecord>> ListLatestAsync(CancellationToken ct)
    {
        var latest = new List<IngestMaintenanceRecord>();
        foreach (var kind in Enum.GetValues<IngestMaintenanceKind>())
        {
            var record = await db.MaintenanceRuns.AsNoTracking().Where(r => r.Kind == kind)
                .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
            if (record is not null) latest.Add(new IngestMaintenanceRecord(kind, record.StartedAt, record.FinishedAt, record.Status));
        }
        return latest;
    }
}
