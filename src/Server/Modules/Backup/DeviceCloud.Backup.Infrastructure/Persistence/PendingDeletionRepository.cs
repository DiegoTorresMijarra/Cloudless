using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class PendingDeletionRepository(BackupDbContext db, IBackupLockHook hook) : IPendingDeletionRepository
{
    public Task<PendingDeletion?> GetAsync(PendingDeletionId id, CancellationToken ct) => db.PendingDeletions.FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<PendingDeletion?> LockAsync(PendingDeletionId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        var guid = id.Value;
        var found = await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup.pending_deletions WHERE \"Id\" = {guid} FOR UPDATE").ToListAsync(ct);
        if (found.Count == 0) return null;
        await hook.AfterLockAsync("pending_deletion", guid.ToString(), ct);
        var cached = db.PendingDeletions.Local.FirstOrDefault(p => p.Id == id);
        if (cached is null) return await db.PendingDeletions.FirstAsync(p => p.Id == id, ct);
        await db.Entry(cached).ReloadAsync(ct);
        return cached;
    }

    public async Task<IReadOnlyList<PendingDeletion>> ListPendingByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct)
    {
        if (jobs.Count == 0) return [];
        var ids = jobs.ToList();
        return await db.PendingDeletions.AsNoTracking().Where(p => ids.Contains(p.JobId) && p.State == PendingDeletionState.Pending).ToListAsync(ct);
    }

    public Task<PendingDeletion?> FindPendingByJobAsync(BackupJobId job, CancellationToken ct) =>
        db.PendingDeletions.FirstOrDefaultAsync(p => p.JobId == job && p.State == PendingDeletionState.Pending, ct);

    public async Task AddAsync(PendingDeletion value, IReadOnlyList<PendingDeletionItem> items, CancellationToken ct)
    {
        db.PendingDeletions.Add(value);
        db.PendingDeletionItems.AddRange(items);
        await db.SaveTranslatedAsync(ct);
        foreach (var item in items) db.Entry(item).State = EntityState.Detached;
    }

    public async Task UpdateAsync(PendingDeletion value, CancellationToken ct)
    {
        if (db.Entry(value).State == EntityState.Detached) db.PendingDeletions.Update(value);
        await db.SaveTranslatedAsync(ct);
    }

    public async Task<IReadOnlyList<PendingDeletionItem>> ListItemsAsync(PendingDeletionId id, int offset, int limit, CancellationToken ct) =>
        await db.PendingDeletionItems.AsNoTracking().Where(i => i.PendingDeletionId == id).OrderBy(i => i.Seq).Skip(offset).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<PendingDeletion>> ListByJobAsync(BackupJobId job, CancellationToken ct) =>
        await db.PendingDeletions.AsNoTracking().Where(p => p.JobId == job).OrderByDescending(p => p.CreatedAt).ToListAsync(ct);

    public Task<int> CountItemsAsync(PendingDeletionId id, CancellationToken ct) =>
        db.PendingDeletionItems.AsNoTracking().CountAsync(i => i.PendingDeletionId == id, ct);

    public async Task UpdateItemsAsync(IReadOnlyList<PendingDeletionItem> items, CancellationToken ct)
    {
        db.PendingDeletionItems.UpdateRange(items);
        await db.SaveTranslatedAsync(ct);
        foreach (var item in items) db.Entry(item).State = EntityState.Detached;
    }

    public IAsyncEnumerable<PendingDeletion> ListExpiredAsync(DateTimeOffset now, CancellationToken ct) =>
        db.PendingDeletions.Where(p => p.State == PendingDeletionState.Pending && p.ExpiresAt <= now).OrderBy(p => p.ExpiresAt).AsAsyncEnumerable();
}
