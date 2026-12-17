using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

/// <summary>Records of the maintenance passes (<c>backup_maintenance_runs</c>). Each call saves on its own: the work of a pass never shares a transaction with its record.</summary>
internal sealed class BackupMaintenanceRuns(BackupDbContext db) : IBackupMaintenanceRuns
{
    public async Task<BackupMaintenanceRun> BeginAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct)
    {
        var record = new BackupMaintenanceRun { Id = Guid.NewGuid(), Kind = kind, StartedAt = now, Status = MaintenanceStatus.Running };
        db.MaintenanceRuns.Add(record);
        await db.SaveChangesAsync(ct);
        return record;
    }

    public async Task EndAsync(Guid id, MaintenanceStatus status, string stats, DateTimeOffset now, CancellationToken ct) =>
        await db.MaintenanceRuns.Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.Stats, stats).SetProperty(r => r.FinishedAt, now), ct);

    /// <summary>The caller holds the lock of the kind, so any record still Running is the leftover of a process that died: it is closed as Failed.</summary>
    public async Task<int> CloseOrphansAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct) =>
        await db.MaintenanceRuns.Where(r => r.Kind == kind && r.Status == MaintenanceStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, MaintenanceStatus.Failed)
                .SetProperty(r => r.Stats, "{\"errorCode\":\"maintenance_interrupted\"}").SetProperty(r => r.FinishedAt, now), ct);

    public async Task<IReadOnlyList<BackupMaintenanceRun>> ListLatestAsync(BackupMaintenanceKind? kind, int perKind, CancellationToken ct)
    {
        var kinds = kind is { } one ? [one] : Enum.GetValues<BackupMaintenanceKind>();
        var all = new List<BackupMaintenanceRun>();
        foreach (var k in kinds)
            all.AddRange(await db.MaintenanceRuns.AsNoTracking().Where(r => r.Kind == k).OrderByDescending(r => r.StartedAt).Take(perKind).ToListAsync(ct));
        return [.. all.OrderByDescending(r => r.StartedAt)];
    }
}
