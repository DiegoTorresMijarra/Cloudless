using System.Globalization;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class BackupRunRepository(BackupDbContext db, IBackupLockHook hook) : IBackupRunRepository
{
    public async Task<IReadOnlyList<BackupRun>> ListLatestByJobsAsync(IReadOnlyCollection<BackupJobId> jobs, CancellationToken ct)
    {
        if (jobs.Count == 0) return [];
        var ids = jobs.Select(j => j.Value).ToArray();
        // One row per job, whatever the length of its history.
        return await db.Runs
            .FromSql($"""SELECT DISTINCT ON ("JobId") *, xmin FROM backup.backup_runs WHERE "JobId" = ANY({ids}) ORDER BY "JobId", "StartedAt" DESC, "Id" DESC""")
            .AsNoTracking().ToListAsync(ct);
    }

    public Task<BackupRun?> GetAsync(BackupRunId id, CancellationToken ct) => db.Runs.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<BackupRun?> LockAsync(BackupRunId id, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        var guid = id.Value;
        var found = await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM backup.backup_runs WHERE \"Id\" = {guid} FOR UPDATE").ToListAsync(ct);
        if (found.Count == 0) return null;
        await hook.AfterLockAsync(BackupLockPoints.Run, guid.ToString(), ct);
        var cached = db.Runs.Local.FirstOrDefault(r => r.Id == id);
        if (cached is null) return await db.Runs.FirstAsync(r => r.Id == id, ct);
        await db.Entry(cached).ReloadAsync(ct); // the lock waited: what this context had read may be stale
        return cached;
    }

    public Task<BackupRun?> FindActiveByJobAsync(BackupJobId job, CancellationToken ct) =>
        db.Runs.FirstOrDefaultAsync(r => r.JobId == job && (r.State == RunState.Planning || r.State == RunState.Uploading), ct);

    public async Task<RunInsertResult> TryAddAsync(BackupRun run, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        var savepoint = $"sp_{Guid.NewGuid():N}";
        if (tx is not null) await tx.CreateSavepointAsync(savepoint, ct);
        db.Runs.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (PersistenceErrors.IsUnique(e, BackupDbContext.ActiveRunIndex))
        {
            // Another transaction inserted the active Run first (this insert waited on its unique entry until it committed).
            db.Entry(run).State = EntityState.Detached;
            if (tx is not null) await tx.RollbackToSavepointAsync(savepoint, ct);
            var existing = await db.Runs.FirstOrDefaultAsync(r => r.JobId == run.JobId && (r.State == RunState.Planning || r.State == RunState.Uploading), ct);
            return existing is null ? throw new BackupBusyException("The active Run of the Job disappeared while it was being read.", e) : RunInsertResult.AlreadyActive(existing);
        }
        catch (DbUpdateException e) when (PersistenceErrors.Postgres(e) is { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } pg)
        {
            db.Entry(run).State = EntityState.Detached;
            throw new BackupUniqueViolationException(pg.ConstraintName ?? "unknown", e);
        }
        if (tx is not null) await tx.ReleaseSavepointAsync(savepoint, ct);
        await hook.AfterLockAsync(BackupLockPoints.Insert, run.JobId.Value.ToString(), ct);
        return RunInsertResult.Added;
    }

    public Task<int> CountStartedSinceAsync(DeviceId device, DateTimeOffset since, CancellationToken ct) =>
        db.Runs.CountAsync(r => r.DeviceId == device && r.StartedAt >= since, ct);

    public async Task UpdateAsync(BackupRun run, CancellationToken ct)
    {
        if (db.Entry(run).State == EntityState.Detached) db.Runs.Update(run);
        await db.SaveTranslatedAsync(ct);
    }

    public async Task<Page<BackupRun>> ListByJobAsync(BackupJobId job, RunQuery query, CancellationToken ct)
    {
        var limit = Math.Clamp(query.Limit, 1, 500);
        IQueryable<BackupRun> runs;
        if (query.Cursor is not null)
        {
            // Row-value keyset in PostgreSQL's own uuid order (the .NET Guid order differs and EF cannot translate CompareTo).
            var (at, id) = ParseCursor(query.Cursor);
            var jobId = job.Value;
            var idValue = id.Value;
            runs = db.Runs.FromSql($"""SELECT *, xmin FROM backup.backup_runs WHERE "JobId" = {jobId} AND ("StartedAt", "Id") < ({at}, {idValue})""").AsNoTracking();
        }
        else runs = db.Runs.AsNoTracking().Where(r => r.JobId == job);
        if (query.State is { } state) runs = runs.Where(r => r.State == state);
        var items = await runs.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(limit + 1).ToListAsync(ct);
        if (items.Count <= limit) return new Page<BackupRun>(items, null);
        items.RemoveAt(limit);
        var last = items[^1];
        return new Page<BackupRun>(items, FormatCursor(last));
    }

    public IAsyncEnumerable<BackupRun> ListInactiveAsync(DateTimeOffset lastActivityBefore, CancellationToken ct) =>
        db.Runs.Where(r => (r.State == RunState.Planning || r.State == RunState.Uploading) && r.LastActivityAt < lastActivityBefore)
            .OrderBy(r => r.LastActivityAt).AsAsyncEnumerable();

    public IAsyncEnumerable<BackupRun> ListActiveByDeviceAsync(DeviceId device, CancellationToken ct) =>
        db.Runs.Where(r => r.DeviceId == device && (r.State == RunState.Planning || r.State == RunState.Uploading)).OrderBy(r => r.StartedAt).AsAsyncEnumerable();

    public IAsyncEnumerable<BackupRun> ListActiveByUserAsync(UserId user, CancellationToken ct) =>
        db.Runs.Where(r => r.UserId == user && (r.State == RunState.Planning || r.State == RunState.Uploading)).OrderBy(r => r.StartedAt).AsAsyncEnumerable();

    public IAsyncEnumerable<BackupRun> ListActiveDevicesRunsAsync(CancellationToken ct) =>
        db.Runs.Where(r => r.State == RunState.Planning || r.State == RunState.Uploading).OrderBy(r => r.StartedAt).AsAsyncEnumerable();

    public IAsyncEnumerable<BackupRun> ListTerminalWithPendingCleanupAsync(CancellationToken ct) =>
        db.Runs.Where(r => r.State != RunState.Planning && r.State != RunState.Uploading && r.CleanupCompletedAt == null)
            .OrderBy(r => r.FinishedAt).AsAsyncEnumerable();

    /// <summary>The cursor is opaque for callers: the start instant of the last Run and its id.</summary>
    private static string FormatCursor(BackupRun run) => $"{run.StartedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}.{run.Id.Value:N}";

    private static (DateTimeOffset At, BackupRunId Id) ParseCursor(string cursor)
    {
        var parts = cursor.Split('.');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks is < 0 or > 3155378975999999999L || !Guid.TryParseExact(parts[1], "N", out var id))
            throw new FormatException("The Run cursor is not valid.");
        return (new DateTimeOffset(ticks, TimeSpan.Zero), new BackupRunId(id));
    }
}
