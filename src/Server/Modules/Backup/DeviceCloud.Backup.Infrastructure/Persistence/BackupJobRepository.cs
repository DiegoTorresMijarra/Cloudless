using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class BackupJobRepository(BackupDbContext db) : IBackupJobRepository
{
    public async Task<IReadOnlyList<BackupJob>> ListAllAsync(CancellationToken ct) =>
        await db.Jobs.AsNoTracking().Where(j => j.DeletedAt == null).ToListAsync(ct);

    public Task<BackupJob?> GetAsync(BackupJobId id, CancellationToken ct) =>
        db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);

    public async Task<IReadOnlyList<BackupJob>> ListByDeviceAsync(DeviceId device, bool includeDeleted, CancellationToken ct)
    {
        var query = db.Jobs.Where(j => j.DeviceId == device);
        if (!includeDeleted) query = query.Where(j => j.DeletedAt == null);
        return await query.OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<BackupJob>> ListByOwnerAsync(UserId owner, CancellationToken ct) =>
        await db.Jobs.Where(j => j.OwnerUserId == owner && j.DeletedAt == null).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).ToListAsync(ct);

    public Task<bool> SourceNameTakenAsync(DeviceId device, NodeId deviceRoot, string normalizedName, BackupJobId? except, CancellationToken ct)
    {
        var jobs = db.Jobs.AsNoTracking().Where(j => j.DeviceId == device && j.DeviceRootNodeId == deviceRoot && j.DeletedAt == null);
        if (except is { } own) jobs = jobs.Where(j => j.Id != own);
        return jobs.SelectMany(j => j.Sources).AnyAsync(s => s.NormalizedName == normalizedName, ct);
    }

    public Task<int> CountActiveByDeviceAsync(DeviceId device, CancellationToken ct) =>
        db.Jobs.CountAsync(j => j.DeviceId == device && j.DeletedAt == null, ct);

    public async Task AddAsync(BackupJob job, CancellationToken ct)
    {
        db.Jobs.Add(job);
        await db.SaveTranslatedAsync(ct); // one statement batch in one transaction: a unique violation leaves no Job row
    }

    public async Task UpdateAsync(BackupJob job, CancellationToken ct)
    {
        if (db.Entry(job).State == EntityState.Detached) db.Jobs.Update(job);
        await db.SaveTranslatedAsync(ct);
    }

    public IAsyncEnumerable<BackupJob> ListOverdueCandidatesAsync(DateTimeOffset now, CancellationToken ct) =>
        db.Jobs.AsNoTracking().Where(j => j.Enabled && j.DeletedAt == null && j.CreatedAt <= now).OrderBy(j => j.CreatedAt).AsAsyncEnumerable();
}
