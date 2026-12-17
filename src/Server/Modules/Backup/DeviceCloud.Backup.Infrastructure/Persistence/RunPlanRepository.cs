using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DeviceCloud.Backup.Infrastructure;

internal sealed class RunPlanRepository(BackupDbContext db) : IRunPlanRepository
{
    public Task<BackupRunBatch?> GetBatchAsync(BackupRunId run, BatchId batch, CancellationToken ct) =>
        db.Batches.AsNoTracking().FirstOrDefaultAsync(b => b.RunId == run && b.BatchId == batch, ct);

    public Task AddBatchAsync(BackupRunBatch batch, IReadOnlyList<BackupRunEntry> entries, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(db, () => Transactions.AtomicAsync(db, async () =>
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO backup.backup_run_batches ("RunId", "BatchId", "RequestHash", "EntryCount", "DeletionCount", "ReceivedAt", "Response")
                VALUES ({batch.RunId.Value}, {batch.BatchId.Value}, {batch.RequestHash}, {batch.EntryCount}, {batch.DeletionCount}, {batch.ReceivedAt.ToUniversalTime()}, {batch.Response}::jsonb)
                """, ct);
            if (entries.Count > 0) await InsertEntriesAsync(entries, ct);
            return 0;
        }, ct));

    // One command for the whole batch: arrays unnested server side (a plan of thousands of entries must not cost thousands of round trips).
    private async Task InsertEntriesAsync(IReadOnlyList<BackupRunEntry> e, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO backup.backup_run_entries
              ("RunId","EntryId","Seq","BatchId","Kind","SourceName","RelativePath","NormalizedKey","Size","SourceMTime","Sha256",
               "Classification","State","ErrorCode","UploadId","ReservedShareBytes","Attempts","NodeId","VersionId","UpdatedAt")
            SELECT t."RunId", t."EntryId", t."Seq", t."BatchId", t."Kind", t."SourceName", t."RelativePath", t."NormalizedKey", t."Size", t."SourceMTime", t."Sha256",
               t."Classification", t."State", t."ErrorCode", t."UploadId", t."ReservedShareBytes", t."Attempts", t."NodeId", t."VersionId", t."UpdatedAt"
            FROM unnest(@runId, @entryId, @seq, @batchId, @kind, @sourceName, @relativePath, @normalizedKey, @size, @sourceMTime, @sha256,
               @classification, @state, @errorCode, @uploadId, @reserved, @attempts, @nodeId, @versionId, @updatedAt)
              AS t("RunId","EntryId","Seq","BatchId","Kind","SourceName","RelativePath","NormalizedKey","Size","SourceMTime","Sha256",
               "Classification","State","ErrorCode","UploadId","ReservedShareBytes","Attempts","NodeId","VersionId","UpdatedAt")
            """;
        static NpgsqlParameter P<T>(string name, NpgsqlDbType type, T[] values) =>
            new(name, NpgsqlDbType.Array | type) { Value = values };
        var parameters = new object[]
        {
            P("runId", NpgsqlDbType.Uuid, e.Select(x => x.RunId.Value).ToArray()),
            P("entryId", NpgsqlDbType.Uuid, e.Select(x => x.EntryId.Value).ToArray()),
            P("seq", NpgsqlDbType.Bigint, e.Select(x => x.Seq).ToArray()),
            P("batchId", NpgsqlDbType.Uuid, e.Select(x => x.BatchId.Value).ToArray()),
            P("kind", NpgsqlDbType.Varchar, e.Select(x => x.Kind.ToString()).ToArray()),
            P("sourceName", NpgsqlDbType.Varchar, e.Select(x => x.SourceName).ToArray()),
            P("relativePath", NpgsqlDbType.Text, e.Select(x => x.RelativePath).ToArray()),
            P("normalizedKey", NpgsqlDbType.Text, e.Select(x => x.NormalizedKey.Value).ToArray()),
            P("size", NpgsqlDbType.Bigint, e.Select(x => x.Size).ToArray()),
            P("sourceMTime", NpgsqlDbType.TimestampTz, e.Select(x => x.SourceMTime?.ToUniversalTime()).ToArray()),
            P("sha256", NpgsqlDbType.Text, e.Select(x => x.Sha256).ToArray()),
            P("classification", NpgsqlDbType.Varchar, e.Select(x => x.Classification?.ToString()).ToArray()),
            P("state", NpgsqlDbType.Varchar, e.Select(x => x.State.ToString()).ToArray()),
            P("errorCode", NpgsqlDbType.Varchar, e.Select(x => x.ErrorCode).ToArray()),
            P("uploadId", NpgsqlDbType.Text, e.Select(x => x.UploadId?.Value).ToArray()),
            P("reserved", NpgsqlDbType.Bigint, e.Select(x => x.ReservedShareBytes).ToArray()),
            P("attempts", NpgsqlDbType.Integer, e.Select(x => x.Attempts).ToArray()),
            P("nodeId", NpgsqlDbType.Uuid, e.Select(x => x.NodeId?.Value).ToArray()),
            P("versionId", NpgsqlDbType.Uuid, e.Select(x => x.VersionId).ToArray()),
            P("updatedAt", NpgsqlDbType.TimestampTz, e.Select(x => x.UpdatedAt.ToUniversalTime()).ToArray()),
        };
        await db.Database.ExecuteSqlRawAsync(sql, parameters, ct);
    }

    public async Task<IReadOnlyDictionary<NormalizedKey, BackupRunEntry>> FindByKeysAsync(BackupRunId run, IReadOnlyCollection<NormalizedKey> keys, CancellationToken ct)
    {
        var values = keys.ToArray();
        var found = await db.Entries.AsNoTracking().Where(x => x.RunId == run && values.Contains(x.NormalizedKey)).ToListAsync(ct);
        return found.ToDictionary(x => x.NormalizedKey);
    }

    public async Task<PlanTotals> GetTotalsAsync(BackupRunId run, CancellationToken ct)
    {
        var row = await db.Entries.AsNoTracking().Where(x => x.RunId == run)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Entries = g.Count(),
                Files = g.Count(x => x.Kind == EntryKind.File),
                Deletions = g.Count(x => x.Kind == EntryKind.Deletion),
                Bytes = g.Where(x => x.Kind == EntryKind.File).Sum(x => x.Size ?? 0L),
            }).FirstOrDefaultAsync(ct);
        return row is null ? new PlanTotals(0, 0, 0, 0) : new PlanTotals(row.Entries, row.Files, row.Deletions, row.Bytes);
    }

    public async Task<PlanClosingTotals> GetClosingTotalsAsync(BackupRunId run, CancellationToken ct)
    {
        var batches = await db.Batches.AsNoTracking().Where(b => b.RunId == run)
            .GroupBy(_ => 1).Select(g => new { Batches = g.Count(), Entries = g.Sum(b => b.EntryCount), Deletions = g.Sum(b => b.DeletionCount) }).FirstOrDefaultAsync(ct);
        var link = await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.Kind == EntryKind.File && x.Classification != null && x.Classification != EntryClassification.Unchanged
                && x.ErrorCode == null)
            .GroupBy(_ => 1).Select(g => new
            {
                Bytes = g.Sum(x => x.ReservedShareBytes),
                Links = g.Count(x => x.Classification == EntryClassification.Link),
                Linked = g.Count(x => x.Classification == EntryClassification.Link && x.State != EntryState.Planned),
            }).FirstOrDefaultAsync(ct);
        return new PlanClosingTotals(batches?.Batches ?? 0, batches?.Entries ?? 0, batches?.Deletions ?? 0, link?.Bytes ?? 0, link?.Links ?? 0, link?.Linked ?? 0);
    }

    public async Task<IReadOnlyList<BackupRunEntry>> ListByStateAsync(BackupRunId run, EntryState state, int batch, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.State == state).OrderBy(x => x.Seq).Take(batch).ToListAsync(ct);

    public async Task<IReadOnlyList<BackupRunEntry>> ListLinksAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.Seq > afterSeq && x.Kind == EntryKind.File && x.Classification == EntryClassification.Link
                && x.State == EntryState.Planned && x.ErrorCode == null)
            .OrderBy(x => x.Seq).Take(batch).ToListAsync(ct);

    public async Task<IReadOnlyList<BackupRunEntry>> ListPendingUploadsAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.Seq > afterSeq && x.Classification == EntryClassification.Upload && x.UploadId != null
                && x.ErrorCode == null && (x.State == EntryState.Planned || x.State == EntryState.Uploading))
            .OrderBy(x => x.Seq).Take(limit).ToListAsync(ct);

    public Task<int> CountPendingUploadsAsync(BackupRunId run, CancellationToken ct) =>
        db.Entries.AsNoTracking().CountAsync(x => x.RunId == run && x.Classification == EntryClassification.Upload && x.UploadId != null
            && x.ErrorCode == null && (x.State == EntryState.Planned || x.State == EntryState.Uploading), ct);

    public async Task<IReadOnlyList<BackupRunEntry>> ListDeletionsAsync(BackupRunId run, long afterSeq, int batch, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.Seq > afterSeq && x.Kind == EntryKind.Deletion && x.State == EntryState.Planned && x.ErrorCode == null)
            .OrderBy(x => x.Seq).Take(batch).ToListAsync(ct);

    public Task<int> CountPendingDeletionsAsync(BackupRunId run, CancellationToken ct) =>
        db.Entries.AsNoTracking().CountAsync(x => x.RunId == run && x.Kind == EntryKind.Deletion && x.State == EntryState.Planned && x.ErrorCode == null, ct);

    public async Task<IReadOnlyList<string>> ListDeletionSourcesAsync(BackupRunId run, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(x => x.RunId == run && x.Kind == EntryKind.Deletion && x.State == EntryState.Planned && x.ErrorCode == null)
            .Select(x => x.SourceName).Distinct().ToListAsync(ct);

    public async Task<IReadOnlySet<NodeId>> FindSeenByLaterRunsAsync(BackupJobId job, DateTimeOffset after, BackupRunId origin, IReadOnlyCollection<NodeId> nodes, CancellationToken ct)
    {
        if (nodes.Count == 0) return new HashSet<NodeId>();
        var values = nodes.ToArray();
        var seen = await (from d in db.Entries.AsNoTracking()
                          where d.RunId == origin && d.Kind == EntryKind.Deletion && d.NodeId != null && values.Contains(d.NodeId.Value)
                          where (from e in db.Entries.AsNoTracking()
                                 join r in db.Runs.AsNoTracking() on e.RunId equals r.Id
                                 where r.JobId == job && r.StartedAt > after && e.Kind == EntryKind.File && e.NormalizedKey == d.NormalizedKey
                                       && (e.State == EntryState.Unchanged || e.State == EntryState.Linked || e.State == EntryState.Uploaded)
                                 select e.RunId).Any()
                          select d.NodeId!.Value).ToListAsync(ct);
        return seen.ToHashSet();
    }

    public Task<BackupRunEntry?> GetEntryAsync(BackupRunId run, EntryId entry, CancellationToken ct) =>
        db.Entries.AsNoTracking().FirstOrDefaultAsync(x => x.RunId == run && x.EntryId == entry, ct);

    public Task<BackupRunEntry?> FindByUploadIdAsync(UploadId upload, CancellationToken ct) =>
        db.Entries.AsNoTracking().FirstOrDefaultAsync(x => x.UploadId == upload, ct);

    public async Task UpdateEntriesAsync(IReadOnlyList<BackupRunEntry> entries, CancellationToken ct)
    {
        db.Entries.UpdateRange(entries);
        try { await db.SaveTranslatedAsync(ct); }
        finally { foreach (var e in entries) db.Entry(e).State = EntityState.Detached; }
    }

    public async Task<int> AddIssuesAsync(BackupRunId run, IReadOnlyList<RunIssue> issues, int max, CancellationToken ct)
    {
        var existing = await db.Issues.AsNoTracking().Where(i => i.RunId == run).Select(i => (int?)i.Seq).MaxAsync(ct);
        var count = await db.Issues.CountAsync(i => i.RunId == run, ct);
        var room = Math.Max(0, max - count);
        var toAdd = issues.Take(room).ToList();
        if (toAdd.Count == 0) return 0;
        var seq = existing ?? 0;
        foreach (var issue in toAdd) issue.Seq = ++seq;
        db.Issues.AddRange(toAdd);
        try { await db.SaveTranslatedAsync(ct); }
        finally { foreach (var i in toAdd) db.Entry(i).State = EntityState.Detached; }
        return toAdd.Count;
    }

    public async Task<IReadOnlyList<EntryTally>> TallyAsync(BackupRunId run, CancellationToken ct) =>
        (await db.Entries.AsNoTracking().Where(e => e.RunId == run)
            .GroupBy(e => new { e.Kind, e.State, e.ErrorCode })
            .Select(g => new { g.Key.Kind, g.Key.State, g.Key.ErrorCode, Count = g.Count(), Bytes = g.Sum(x => x.Size ?? 0) })
            .ToListAsync(ct)).Select(g => new EntryTally(g.Kind, g.State, g.ErrorCode, g.Count, g.Bytes)).ToList();

    public async Task<IReadOnlyList<BackupRunEntry>> ListFailedAsync(BackupRunId run, long afterSeq, int limit, CancellationToken ct) =>
        await db.Entries.AsNoTracking().Where(e => e.RunId == run && e.Seq > afterSeq && e.ErrorCode != null
                && (e.State == EntryState.Failed || e.State == EntryState.HashMismatch || e.State == EntryState.Skipped))
            .OrderBy(e => e.Seq).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<RunIssue>> ListIssuesAsync(BackupRunId run, CancellationToken ct) =>
        await db.Issues.AsNoTracking().Where(i => i.RunId == run).OrderBy(i => i.Seq).ToListAsync(ct);

    public Task<int> PurgeEntriesAsync(DateTimeOffset finishedBefore, int batch, CancellationToken ct) =>
        Transactions.AtomicAsync(db, async () =>
        {
            var before = finishedBefore.ToUniversalTime();
            var removed = await db.Database.ExecuteSqlAsync($"""
                DELETE FROM backup.backup_run_entries e
                USING (SELECT x."RunId", x."EntryId" FROM backup.backup_run_entries x
                       JOIN backup.backup_runs r ON r."Id" = x."RunId"
                       WHERE r."State" NOT IN ('Planning','Uploading') AND r."FinishedAt" < {before}
                       LIMIT {batch}) d
                WHERE e."RunId" = d."RunId" AND e."EntryId" = d."EntryId"
                """, ct);
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM backup.backup_run_batches b
                USING backup.backup_runs r
                WHERE r."Id" = b."RunId" AND r."State" NOT IN ('Planning','Uploading') AND r."FinishedAt" < {before}
                  AND NOT EXISTS (SELECT 1 FROM backup.backup_run_entries e WHERE e."RunId" = b."RunId")
                """, ct);
            return removed;
        }, ct);
}
