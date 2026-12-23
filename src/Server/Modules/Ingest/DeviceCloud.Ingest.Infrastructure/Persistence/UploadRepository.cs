using System.Runtime.CompilerServices;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Ingest.Infrastructure;

internal sealed class UploadRepository(IngestDbContext db, IIngestLockHook hook) : IUploadRepository
{
    private static readonly UploadState[] OpenStates = [UploadState.Receiving, UploadState.Received, UploadState.PendingRetry];
    private static readonly UploadState[] TerminalStates = [UploadState.Committed, UploadState.HashMismatch, UploadState.Failed, UploadState.Cancelled];

    public Task<Upload?> GetAsync(UploadId id, CancellationToken ct) =>
        db.Uploads.FirstOrDefaultAsync(u => u.Id == id, ct);

    public async Task<Upload?> LockAsync(UploadId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        var value = id.Value;
        var locked = await db.Database
            .SqlQuery<string>($"SELECT \"Id\" AS \"Value\" FROM ingest.uploads WHERE \"Id\" = {value} FOR UPDATE")
            .ToListAsync(ct);
        if (locked.Count == 0) return null;
        await hook.AfterLockAsync(IngestLockPoints.Upload, value, ct);
        // The row is locked: reload so the entity is never older than the lock.
        var entity = await db.Uploads.FirstAsync(u => u.Id == id, ct);
        await db.Entry(entity).ReloadAsync(ct);
        return entity;
    }

    public async Task<Upload?> LockByTusResourceAsync(TusResourceId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockByTusResourceAsync));
        var value = id.Value;
        var locked = await db.Database
            .SqlQuery<string>($"SELECT \"Id\" AS \"Value\" FROM ingest.uploads WHERE \"TusResourceId\" = {value} FOR UPDATE")
            .ToListAsync(ct);
        if (locked.Count == 0) return null;
        await hook.AfterLockAsync(IngestLockPoints.Upload, locked[0], ct);
        var uploadId = new UploadId(locked[0]);
        var entity = await db.Uploads.FirstAsync(u => u.Id == uploadId, ct);
        await db.Entry(entity).ReloadAsync(ct);
        return entity;
    }

    public async Task<IReadOnlyList<Upload>> AddManyAsync(IReadOnlyList<Upload> uploads, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(AddManyAsync));
        var result = new List<Upload>(uploads.Count);
        foreach (var upload in uploads)
        {
            var existing = await FindByGrantAsync(upload.CorrelationId, upload.GrantKey, ct);
            if (existing is not null) { result.Add(existing); continue; }

            await db.Database.CurrentTransaction!.CreateSavepointAsync("add_upload", ct);
            try
            {
                db.Uploads.Add(upload);
                await db.SaveTranslatedAsync(ct);
                await db.Database.CurrentTransaction!.ReleaseSavepointAsync("add_upload", ct);
                await hook.AfterLockAsync(IngestLockPoints.Insert, upload.GrantKey, ct);
                result.Add(upload);
            }
            catch (IngestUniqueViolationException e) when (e.Constraint == IngestDbContext.CorrelationGrantIndex)
            {
                // Another transaction registered the same grant first: its rows win and ours are discarded.
                await db.Database.CurrentTransaction!.RollbackToSavepointAsync("add_upload", ct);
                db.ChangeTracker.Clear();
                var winner = await FindByGrantAsync(upload.CorrelationId, upload.GrantKey, ct)
                    ?? throw new IngestConcurrencyException("The grant was registered and removed concurrently.", e);
                result.Add(winner);
            }
        }
        return result;
    }

    private Task<Upload?> FindByGrantAsync(CorrelationId correlation, string grantKey, CancellationToken ct) =>
        db.Uploads.FirstOrDefaultAsync(u => u.CorrelationId == correlation && u.GrantKey == grantKey, ct);

    public async Task UpdateAsync(Upload upload, CancellationToken ct)
    {
        if (db.Entry(upload).State == EntityState.Detached) db.Uploads.Update(upload);
        await db.SaveTranslatedAsync(ct);
    }

    public async Task<int> ActivateAsync(CorrelationId correlation, QuotaReservationId? reservation, DateTimeOffset now, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(ActivateAsync));
        var correlationValue = correlation.Value;
        // Locks in UploadId order (ingest.md 6.6).
        await db.Database
            .SqlQuery<string>($"SELECT \"Id\" AS \"Value\" FROM ingest.uploads WHERE \"CorrelationId\" = {correlationValue} ORDER BY \"Id\" FOR UPDATE")
            .ToListAsync(ct);
        var rows = await db.Uploads.Where(u => u.CorrelationId == correlation).OrderBy(u => u.Id).ToListAsync(ct);
        foreach (var row in rows) await db.Entry(row).ReloadAsync(ct);

        var moved = 0;
        foreach (var row in rows)
        {
            if (row.Activate(reservation, now) != Transition.Applied) continue;
            moved++;
            await db.SaveTranslatedAsync(ct);
            await hook.AfterLockAsync(IngestLockPoints.ActivateRow, moved.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        }
        return moved;
    }

    public const string AdmissionKey = "ingest:staging-admission";

    public async Task LockStagingAdmissionAsync(CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockStagingAdmissionAsync));
        var key = AdmissionKey;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        await hook.AfterLockAsync(IngestLockPoints.Admission, key, ct);
    }

    public async Task<OpenUploadCounts> CountOpenByKindAsync(CancellationToken ct)
    {
        var counts = await db.Uploads.AsNoTracking().Where(u => !TerminalStates.Contains(u.State))
            .GroupBy(u => u.Kind).Select(g => new { Kind = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Of(UploadKind kind) => counts.Where(c => c.Kind == kind).Sum(c => c.Count);
        return new OpenUploadCounts(Of(UploadKind.Backup), Of(UploadKind.Interactive));
    }

    public async Task<long> SumOutstandingStagingBytesAsync(CancellationToken ct)
    {
        var open = new[] { "Receiving", "Received", "PendingRetry", "Finalizing" };
        // Σ (Size - Offset) of the uploads that still hold or may take staging space.
        var sum = await db.Database
            .SqlQuery<long>($"SELECT COALESCE(SUM(\"Size\" - \"Offset\"), 0)::bigint AS \"Value\" FROM ingest.uploads WHERE \"State\" = ANY({open})")
            .SingleAsync(ct);
        return sum;
    }

    public async Task<IReadOnlyList<Upload>> ListNonTerminalAsync(CorrelationId correlation, CancellationToken ct) =>
        await db.Uploads.AsNoTracking()
            .Where(u => u.CorrelationId == correlation && !TerminalStates.Contains(u.State))
            .OrderBy(u => u.Id).ToListAsync(ct);

    public async Task LockUserRegistrationAsync(UserId user, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockUserRegistrationAsync));
        var key = $"ingest:interactive-registration:{user.Value:N}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        await hook.AfterLockAsync(IngestLockPoints.Admission, key, ct);
    }

    public Task<int> CountOpenInteractiveAsync(UserId user, CancellationToken ct) =>
        db.Uploads.AsNoTracking()
            .CountAsync(u => u.UserId == user && u.Kind == UploadKind.Interactive && !TerminalStates.Contains(u.State), ct);

    public async Task<IReadOnlyList<Upload>> ListByCorrelationAsync(CorrelationId correlation, CancellationToken ct) =>
        await db.Uploads.AsNoTracking()
            .Where(u => u.CorrelationId == correlation)
            .OrderBy(u => u.Id).ToListAsync(ct);

    public async Task<DeviceUploadUsage> GetDeviceUsageAsync(DeviceId device, CancellationToken ct)
    {
        var rows = await db.Uploads.AsNoTracking()
            .Where(u => u.DeviceId == device && OpenStates.Contains(u.State))
            .Select(u => u.Size).ToListAsync(ct);
        return new DeviceUploadUsage(rows.Count, rows.Sum());
    }

    public async Task<DeviceUploadUsage> GetUserUsageAsync(UserId user, CancellationToken ct)
    {
        var rows = await db.Uploads.AsNoTracking()
            .Where(u => u.UserId == user && u.Kind == UploadKind.Interactive && OpenStates.Contains(u.State))
            .Select(u => u.Size).ToListAsync(ct);
        return new DeviceUploadUsage(rows.Count, rows.Sum());
    }

    public async Task<DateTimeOffset?> GetLastActivityAsync(CorrelationId correlation, CancellationToken ct) =>
        await db.Uploads.AsNoTracking().Where(u => u.CorrelationId == correlation)
            .Select(u => (DateTimeOffset?)u.LastActivityAt).MaxAsync(ct);

    public async IAsyncEnumerable<Upload> ListInactiveAsync(DateTimeOffset lastActivityBefore, [EnumeratorCancellation] CancellationToken ct)
    {
        var batch = await db.Uploads.AsNoTracking()
            .Where(u => OpenStates.Contains(u.State) && u.LastActivityAt < lastActivityBefore)
            .OrderBy(u => u.LastActivityAt).ToListAsync(ct);
        foreach (var upload in batch) yield return upload;
    }

    public async IAsyncEnumerable<Upload> ListStalledFinalizationsAsync(DateTimeOffset leaseBefore, [EnumeratorCancellation] CancellationToken ct)
    {
        var batch = await db.Uploads.AsNoTracking()
            .Where(u => u.State == UploadState.Finalizing && u.FinalizeLeaseUntil < leaseBefore)
            .OrderBy(u => u.FinalizeLeaseUntil).ToListAsync(ct);
        foreach (var upload in batch) yield return upload;
    }

    public async IAsyncEnumerable<Upload> ListUnstartedAsync(DateTimeOffset createdBefore, [EnumeratorCancellation] CancellationToken ct)
    {
        var batch = await db.Uploads.AsNoTracking()
            .Where(u => (u.State == UploadState.Waiting || u.State == UploadState.Ready) && u.CreatedAt < createdBefore)
            .OrderBy(u => u.CreatedAt).ToListAsync(ct);
        foreach (var upload in batch) yield return upload;
    }

    public Task<bool> IsStagingKeyLiveAsync(StagingKey key, CancellationToken ct) =>
        db.Uploads.AsNoTracking().AnyAsync(u => u.StagingKey == key && !TerminalStates.Contains(u.State), ct);
}
