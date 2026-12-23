using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

/// <summary>
/// <see cref="IThumbnailRepository"/> (issue 0066). Every hash in a raw statement is cast to <c>char(64)</c> (a text parameter would not use the index).
/// The lease token is <c>LeasedUntil</c>, truncated to microseconds so that what the worker keeps is exactly what PostgreSQL stored.
/// </summary>
internal sealed class ThumbnailRepository(StorageDbContext db) : IThumbnailRepository
{
    private const int MaxErrorLength = 500;

    public async Task<bool> EnqueueAsync(BlobHash source, DateTimeOffset now, CancellationToken ct)
    {
        var key = source.Value;
        var when = now.ToUniversalTime();
        // Only a Present Blob is queued (a row of another state is being reserved or deleted); the foreign key makes the insert wait for a sweep.
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.thumbnail_tasks ("BlobHash", "Status", "Attempts", "CreatedAt", "UpdatedAt")
            SELECT b."Hash", 'Pending', 0, {when}, {when} FROM storage.blobs b WHERE b."Hash" = {key}::char(64) AND b."State" = 'Present'
            ON CONFLICT ("BlobHash") DO NOTHING
            """, ct);
        return inserted == 1;
    }

    public async Task<ThumbnailTask?> ClaimNextAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        var at = now.ToUniversalTime();
        var until = new DateTimeOffset((at + lease).UtcTicks / 10 * 10, TimeSpan.Zero);
        // One statement, one implicit transaction: the row is claimed and the lock is gone when it returns. SKIP LOCKED lets other workers take the next one.
        var rows = await RawSql.QueryAsync(db, """
            UPDATE storage.thumbnail_tasks SET "Status" = 'Processing', "Attempts" = "Attempts" + 1, "LeasedUntil" = @until, "UpdatedAt" = @now
            WHERE "BlobHash" = (
                SELECT "BlobHash" FROM storage.thumbnail_tasks
                WHERE ("Status" = 'Pending' AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= @now))
                   OR ("Status" = 'Processing' AND "LeasedUntil" <= @now)
                ORDER BY "CreatedAt" LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING "BlobHash", "Status", "Attempts", "NextAttemptAt", "LeasedUntil", "LastError", "CreatedAt", "UpdatedAt"
            """, r => new ThumbnailTask(
                new BlobHash(r.GetString(0)), Enum.Parse<ThumbnailStatus>(r.GetString(1)), r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.GetFieldValue<DateTimeOffset>(6), r.GetFieldValue<DateTimeOffset>(7)),
            ct, ("@until", until), ("@now", at));
        return rows.SingleOrDefault();
    }

    public async Task<bool> CompleteAsync(BlobHash source, DateTimeOffset lease, IReadOnlyList<Thumbnail> thumbnails, DateTimeOffset now, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(CompleteAsync));
        var key = source.Value;
        var when = now.ToUniversalTime();
        var token = lease.ToUniversalTime();
        // The lease decides: another worker that took the task over after the expiry owns the result.
        var held = await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.thumbnail_tasks SET "Status" = 'Ready', "LeasedUntil" = NULL, "NextAttemptAt" = NULL, "LastError" = NULL, "UpdatedAt" = {when}
            WHERE "BlobHash" = {key}::char(64) AND "Status" = 'Processing' AND "LeasedUntil" = {token}
            """, ct);
        if (held == 0)
            return false;
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.thumbnails WHERE \"BlobHash\" = {key}::char(64)", ct);
        foreach (var t in thumbnails)
        {
            var size = t.Size.ToString();
            var thumb = t.ThumbBlob.Value;
            var created = t.CreatedAt.ToUniversalTime();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO storage.thumbnails ("BlobHash", "Size", "ThumbBlobHash", "Width", "Height", "CreatedAt")
                VALUES ({key}::char(64), {size}, {thumb}::char(64), {t.Width}, {t.Height}, {created})
                """, ct);
        }
        return true;
    }

    public async Task<bool> ReleaseAsync(BlobHash source, DateTimeOffset lease, ThumbnailStatus status, DateTimeOffset? nextAttemptAt, string? error, DateTimeOffset now, CancellationToken ct, bool refundAttempt = false)
    {
        var key = source.Value;
        var when = now.ToUniversalTime();
        var token = lease.ToUniversalTime();
        var refund = refundAttempt ? 1 : 0;
        var state = status.ToString();
        var next = nextAttemptAt?.ToUniversalTime();
        var message = error is { Length: > MaxErrorLength } ? error[..MaxErrorLength] : error;
        var released = await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.thumbnail_tasks SET "Status" = {state}, "NextAttemptAt" = {next}, "LeasedUntil" = NULL, "LastError" = {message}, "UpdatedAt" = {when}, "Attempts" = "Attempts" - {refund}
            WHERE "BlobHash" = {key}::char(64) AND "Status" = 'Processing' AND "LeasedUntil" = {token}
            """, ct);
        return released == 1;
    }

    public async Task<bool> DiscardAsync(BlobHash source, DateTimeOffset lease, CancellationToken ct)
    {
        var key = source.Value;
        var token = lease.ToUniversalTime();
        var removed = await db.Database.ExecuteSqlAsync($"""
            DELETE FROM storage.thumbnail_tasks WHERE "BlobHash" = {key}::char(64) AND "Status" = 'Processing' AND "LeasedUntil" = {token}
            """, ct);
        return removed == 1;
    }

    public async Task<ThumbnailTask?> GetTaskAsync(BlobHash source, CancellationToken ct)
    {
        var key = source.Value;
        var r = await db.ThumbnailTasks.AsNoTracking().FirstOrDefaultAsync(t => t.BlobHash == key, ct);
        return r is null ? null : new ThumbnailTask(source, r.Status, r.Attempts, r.NextAttemptAt, r.LeasedUntil, r.LastError, r.CreatedAt, r.UpdatedAt);
    }

    public async Task<Thumbnail?> GetAsync(BlobHash source, ThumbnailSize size, CancellationToken ct)
    {
        var key = source.Value;
        var r = await db.Thumbnails.AsNoTracking().FirstOrDefaultAsync(t => t.BlobHash == key && t.Size == size, ct);
        return r is null ? null : new Thumbnail(source, r.Size, new BlobHash(r.ThumbBlobHash), r.Width, r.Height, r.CreatedAt);
    }

    public async Task<ThumbnailBacklog> CountBacklogAsync(CancellationToken ct)
    {
        var counts = await db.ThumbnailTasks.AsNoTracking().GroupBy(t => t.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Of(ThumbnailStatus status) => counts.Where(c => c.Status == status).Sum(c => c.Count);
        return new ThumbnailBacklog(Of(ThumbnailStatus.Pending) + Of(ThumbnailStatus.Processing), Of(ThumbnailStatus.Failed));
    }
}
