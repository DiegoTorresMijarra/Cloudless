using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

internal sealed class FileVersionRepository(StorageDbContext db) : IFileVersionRepository
{
    public async Task<FileVersion?> GetAsync(FileVersionId id, CancellationToken ct) =>
        (await db.FileVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id.Value, ct))?.ToDomain();

    public async Task<FileVersion?> GetCurrentAsync(NodeId file, CancellationToken ct) =>
        (await db.FileVersions.AsNoTracking().FirstOrDefaultAsync(v => v.NodeId == file.Value && v.IsCurrent, ct))?.ToDomain();

    public async Task<IReadOnlyDictionary<NodeId, FileVersion>> GetCurrentManyAsync(IReadOnlyCollection<NodeId> nodes, CancellationToken ct)
    {
        if (nodes.Count == 0)
            return new Dictionary<NodeId, FileVersion>();
        var ids = nodes.Select(n => n.Value).ToArray();
        var rows = await db.FileVersions.AsNoTracking().Where(v => ids.Contains(v.NodeId) && v.IsCurrent).ToListAsync(ct);
        return rows.Select(r => r.ToDomain()).ToDictionary(v => v.NodeId);
    }

    public async Task<IReadOnlyList<FileVersion>> ListAsync(NodeId file, CancellationToken ct) =>
        (await db.FileVersions.AsNoTracking().Where(v => v.NodeId == file.Value)
            .OrderByDescending(v => v.SourceMTime).ThenByDescending(v => v.UploadedAt).ThenByDescending(v => v.Id)
            .ToListAsync(ct)).Select(r => r.ToDomain()).ToList();

    public async Task LockIdempotencyKeyAsync(string key, CancellationToken ct)
    {
        var lockName = "commit-version:" + key;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockName}, 0))", ct);
    }

    public async Task<IdempotentVersion?> FindByIdempotencyKeyAsync(string key, CancellationToken ct)
    {
        // One statement: a Version deleted meanwhile is in one of the two tables, never in neither.
        var live = from v in db.FileVersions
                   where v.IdempotencyKey == key
                   join n in db.Nodes on v.NodeId equals n.Id
                   select new { VersionId = v.Id, v.NodeId, FileName = n.Name, v.IsCurrent };
        var deleted = db.DeletedIdempotencyKeys.Where(k => k.IdempotencyKey == key)
            .Select(k => new { k.VersionId, k.NodeId, k.FileName, IsCurrent = false });
        var found = await live.Concat(deleted).FirstOrDefaultAsync(ct);
        return found is null ? null : new IdempotentVersion(new FileVersionId(found.VersionId), new NodeId(found.NodeId), found.FileName, found.IsCurrent);
    }

    public Task AddAsync(FileVersion version, CancellationToken ct) =>
        PersistenceErrors.TranslatingAsync(async () =>
        {
            var row = FileVersionRow.From(version);
            db.FileVersions.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                db.Entry(row).State = EntityState.Detached;
            }
            return 0;
        });

    public async Task UpdateAsync(FileVersion version, CancellationToken ct)
    {
        var row = await db.FileVersions.FirstOrDefaultAsync(v => v.Id == version.Id.Value, ct)
                  ?? throw new InvalidOperationException($"Version {version.Id.Value} does not exist.");
        row.CopyFrom(version);
        try
        {
            await PersistenceErrors.TranslatingAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return 0;
            });
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
    }

    public async Task DeleteAsync(FileVersionId id, CancellationToken ct) =>
        await db.FileVersions.Where(v => v.Id == id.Value).ExecuteDeleteAsync(ct);

    public async Task<bool> TryDeleteAsync(FileVersionId id, CancellationToken ct) =>
        await db.FileVersions.Where(v => v.Id == id.Value).ExecuteDeleteAsync(ct) > 0;

    public async Task<IReadOnlyList<RetentionCandidate>> ListRetentionCandidatesAsync(DateTimeOffset now, int batch, NodeId? afterFile, CancellationToken ct)
    {
        var nowUtc = now.ToUniversalTime();
        Guid? after = afterFile?.Value;
        // Per active File: the policy of its nearest override (smallest NodeClosure depth) or else the one of its Space; its non-current Versions
        // numbered newest first (section 2.4) and filtered with the rule of RetentionEvaluator (SupersededAt <= now - MaxAgeDays).
        var rows = await db.Database.SqlQuery<RetentionCandidateRow>($"""
            WITH files AS (
                SELECT n."Id",
                       COALESCE(o."VersioningEnabled", s."VersioningEnabled") AS enabled,
                       CASE WHEN o."NodeId" IS NULL THEN s."MaxVersions" ELSE o."MaxVersions" END AS max_versions,
                       CASE WHEN o."NodeId" IS NULL THEN s."MaxAgeDays" ELSE o."MaxAgeDays" END AS max_age_days
                FROM storage.nodes n
                JOIN storage.spaces s ON s."Id" = n."SpaceId"
                LEFT JOIN LATERAL (
                    SELECT ov.* FROM storage.node_closure c
                    JOIN storage.node_versioning_overrides ov ON ov."NodeId" = c."AncestorId"
                    WHERE c."DescendantId" = n."Id" ORDER BY c."Depth" LIMIT 1) o ON TRUE
                WHERE n."Kind" = 'File' AND n."State" = 'Active' AND s."State" = 'Active' AND ({after}::uuid IS NULL OR n."Id" > {after}::uuid)),
            ranked AS (
                SELECT v."NodeId", v."Id", v."SupersededAt", v."IsCurrent", f.enabled, f.max_versions, f.max_age_days,
                       ROW_NUMBER() OVER (PARTITION BY v."NodeId" ORDER BY v."SourceMTime" DESC, v."UploadedAt" DESC, v."Id" DESC) AS rn
                FROM storage.file_versions v JOIN files f ON f."Id" = v."NodeId"
                WHERE NOT v."IsCurrent")
            SELECT r."NodeId" AS "FileId", r."Id" AS "VersionId" FROM ranked r
            WHERE (NOT r.enabled
                   OR (r.max_versions IS NOT NULL AND r.rn > r.max_versions)
                   OR (r.max_age_days IS NOT NULL AND r."SupersededAt" <= {nowUtc}::timestamptz - r.max_age_days * interval '24 hours'))
            ORDER BY r."NodeId", r."Id"
            LIMIT {batch}
            """).ToListAsync(ct);
        return rows.Select(r => new RetentionCandidate(new NodeId(r.FileId), new FileVersionId(r.VersionId))).ToList();
    }

    private sealed record RetentionCandidateRow(Guid FileId, Guid VersionId);

    public async Task<int> CountRetentionCandidatesAsync(NodeId subtreeRoot, VersioningPolicy policy, DateTimeOffset now, CancellationToken ct)
    {
        var root = subtreeRoot.Value;
        var enabled = policy.Enabled;
        int? maxVersions = policy.MaxVersions;
        // Same rule as RetentionEvaluator: SupersededAt <= now - MaxAgeDays.
        DateTimeOffset? cutoff = policy.MaxAgeDays is { } days ? now.AddDays(-days).ToUniversalTime() : null;
        // The Files that inherit the policy: active, in the subtree and with no override on their path below the root (the root's own is not
        // looked at). Then the non-current Versions of each File are numbered newest first by the order key of section 2.4, and counted.
        return await db.Database.SqlQuery<int>($"""
            WITH files AS (
                SELECT n."Id" FROM storage.nodes n
                JOIN storage.node_closure c ON c."DescendantId" = n."Id" AND c."AncestorId" = {root}
                WHERE n."Kind" = 'File' AND n."State" = 'Active'
                  AND NOT EXISTS (
                      SELECT 1 FROM storage.node_closure below
                      JOIN storage.node_versioning_overrides o ON o."NodeId" = below."DescendantId"
                      JOIN storage.node_closure onpath ON onpath."AncestorId" = below."DescendantId" AND onpath."DescendantId" = n."Id"
                      WHERE below."AncestorId" = {root} AND below."Depth" > 0)),
            ranked AS (
                SELECT v."SupersededAt",
                       ROW_NUMBER() OVER (PARTITION BY v."NodeId" ORDER BY v."SourceMTime" DESC, v."UploadedAt" DESC, v."Id" DESC) AS rn
                FROM storage.file_versions v JOIN files f ON f."Id" = v."NodeId"
                WHERE NOT v."IsCurrent")
            SELECT count(*)::int AS "Value" FROM ranked
            WHERE NOT {enabled}::boolean
               OR ({maxVersions}::int IS NOT NULL AND rn > {maxVersions}::int)
               OR ({cutoff}::timestamptz IS NOT NULL AND "SupersededAt" <= {cutoff}::timestamptz)
            """).SingleAsync(ct);
    }
}

internal sealed class NodeVersioningOverrideRepository(StorageDbContext db) : INodeVersioningOverrideRepository
{
    public async Task<NodeVersioningOverride?> GetAsync(NodeId node, CancellationToken ct)
    {
        var r = await db.VersioningOverrides.AsNoTracking().FirstOrDefaultAsync(o => o.NodeId == node.Value, ct);
        return r is null
            ? null
            : new NodeVersioningOverride(new NodeId(r.NodeId), VersioningPolicy.Create(r.VersioningEnabled, r.MaxVersions, r.MaxAgeDays), r.SetAt,
                new PrincipalRef(r.SetByType, r.SetById, new UserId(r.SetByUserId)));
    }

    public async Task<VersioningPolicy?> FindNearestAsync(NodeId node, CancellationToken ct) =>
        (await FindNearestOverrideAsync(node, ct))?.Policy;

    public async Task<NodeVersioningOverride?> FindNearestOverrideAsync(NodeId node, CancellationToken ct)
    {
        // The Node itself has depth 0, its parent 1, and so on: the smallest depth is the nearest override.
        var r = await db.NodeClosure.AsNoTracking().Where(c => c.DescendantId == node.Value)
            .Join(db.VersioningOverrides.AsNoTracking(), c => c.AncestorId, o => o.NodeId, (c, o) => new { c.Depth, Override = o })
            .OrderBy(x => x.Depth).Select(x => x.Override).FirstOrDefaultAsync(ct);
        return r is null
            ? null
            : new NodeVersioningOverride(new NodeId(r.NodeId), VersioningPolicy.Create(r.VersioningEnabled, r.MaxVersions, r.MaxAgeDays), r.SetAt,
                new PrincipalRef(r.SetByType, r.SetById, new UserId(r.SetByUserId)));
    }

    public async Task SetAsync(NodeVersioningOverride value, CancellationToken ct)
    {
        var node = value.NodeId.Value;
        var p = value.Policy;
        var at = value.SetAt.ToUniversalTime();
        var type = value.SetBy.Type.ToString();
        var by = value.SetBy.Id;
        var owner = value.SetBy.OwnerUserId.Value;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.node_versioning_overrides ("NodeId", "VersioningEnabled", "MaxVersions", "MaxAgeDays", "SetAt", "SetByType", "SetById", "SetByUserId")
            VALUES ({node}, {p.Enabled}, {p.MaxVersions}, {p.MaxAgeDays}, {at}, {type}, {by}, {owner})
            ON CONFLICT ("NodeId") DO UPDATE SET "VersioningEnabled" = EXCLUDED."VersioningEnabled", "MaxVersions" = EXCLUDED."MaxVersions",
                "MaxAgeDays" = EXCLUDED."MaxAgeDays", "SetAt" = EXCLUDED."SetAt", "SetByType" = EXCLUDED."SetByType",
                "SetById" = EXCLUDED."SetById", "SetByUserId" = EXCLUDED."SetByUserId"
            """, ct);
    }

    public async Task RemoveAsync(NodeId node, CancellationToken ct) =>
        await db.VersioningOverrides.Where(o => o.NodeId == node.Value).ExecuteDeleteAsync(ct);
}

internal sealed class UserQuotaRepository(StorageDbContext db) : IUserQuotaRepository
{
    public async Task<UserQuota?> GetAsync(UserId user, CancellationToken ct)
    {
        var r = await db.UserQuotas.AsNoTracking().FirstOrDefaultAsync(q => q.UserId == user.Value, ct);
        return r is null ? null : new UserQuota(new UserId(r.UserId), r.QuotaBytes);
    }

    public async Task<UserQuota?> GetForUpdateAsync(UserId user, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(GetForUpdateAsync));
        // A row lock cannot cover a row that does not exist yet, so the writers of one user are serialized with a transaction-scoped advisory lock.
        var key = $"storage.user_quota:{user.Value:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        return await GetAsync(user, ct);
    }

    public async Task SetAsync(UserQuota quota, CancellationToken ct)
    {
        if (quota.QuotaBytes is < 0)
            throw new StorageDomainException(StorageErrorCodes.InvalidQuota, "A quota is zero or more bytes, or null for no limit.");
        var user = quota.UserId.Value;
        var bytes = quota.QuotaBytes;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.user_quotas ("UserId", "QuotaBytes") VALUES ({user}, {bytes})
            ON CONFLICT ("UserId") DO UPDATE SET "QuotaBytes" = EXCLUDED."QuotaBytes"
            """, ct);
    }

    public async Task RemoveAsync(UserId user, CancellationToken ct) =>
        await db.UserQuotas.Where(q => q.UserId == user.Value).ExecuteDeleteAsync(ct);
}

/// <summary>The Blob index. Rows are locked with <c>FOR UPDATE</c> by hash order (section 6.4); the garbage collector (0063) adds the rest.</summary>
internal sealed class BlobIndex(StorageDbContext db, IStorageLockHook hook) : IBlobIndex
{
    private static BlobRecord ToRecord(BlobRow r) => new(new BlobHash(r.Hash), r.Size, r.ReservedAt, r.StoredAt, r.RefCount, r.State, r.OrphanedAt, r.DeletingSince);

    public async Task<BlobRecord?> GetAsync(BlobHash hash, CancellationToken ct)
    {
        var value = hash.Value;
        var r = await db.Blobs.AsNoTracking().FirstOrDefaultAsync(b => b.Hash == value, ct);
        return r is null ? null : ToRecord(r);
    }

    private async Task<BlobRow?> LockRowAsync(string hash, CancellationToken ct)
    {
        var rows = await db.Blobs.FromSql($"SELECT * FROM storage.blobs WHERE \"Hash\" = {hash}::char(64) FOR UPDATE").AsNoTracking().ToListAsync(ct);
        await hook.AfterLockAsync(StorageLockPoints.Blob, hash, ct);
        return rows.Count == 0 ? null : rows[0];
    }

    public async Task<BlobRecord?> LockAsync(BlobHash hash, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        var r = await LockRowAsync(hash.Value, ct);
        return r is null ? null : ToRecord(r);
    }

    public async Task<IReadOnlyList<BlobRecord>> LockManyAsync(IReadOnlyCollection<BlobHash> hashes, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockManyAsync));
        var locked = new List<BlobRecord>();
        // Hashes are lowercase hexadecimal: ordinal order is the order of the text column (collation C is not needed for equal-length ASCII).
        foreach (var hash in hashes.Select(h => h.Value).Distinct().OrderBy(h => h, StringComparer.Ordinal))
        {
            var r = await LockRowAsync(hash, ct);
            if (r is not null) locked.Add(ToRecord(r));
        }
        await hook.AfterLockAsync(StorageLockPoints.Blobs, string.Join(',', locked.Select(l => l.Hash.Value)), ct);
        return locked;
    }

    public async Task<BlobReservation> ReserveAsync(BlobHash hash, long size, DateTimeOffset at, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(ReserveAsync));
        var key = hash.Value;
        var when = at.ToUniversalTime();
        // A concurrent GC can delete the row between the conflict and the lock: look again (a few times at most).
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO storage.blobs ("Hash", "Size", "ReservedAt", "RefCount", "State") VALUES ({key}, {size}, {when}, 0, 'Pending')
                ON CONFLICT ("Hash") DO NOTHING
                """, ct);
            if (inserted == 1)
            {
                await hook.AfterLockAsync(StorageLockPoints.Blob, key, ct); // the insert holds the row
                return BlobReservation.Reserved;
            }

            var row = await LockRowAsync(key, ct);
            if (row is null) continue;
            switch (row.State)
            {
                case BlobState.Pending:
                    await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"ReservedAt\" = {when}, \"Size\" = {size} WHERE \"Hash\" = {key}::char(64)", ct);
                    return BlobReservation.Reserved;
                case BlobState.Present:
                    await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = NULL WHERE \"Hash\" = {key}::char(64)", ct);
                    return BlobReservation.AlreadyPresent;
                default:
                    return BlobReservation.Unavailable;
            }
        }
        return BlobReservation.Unavailable;
    }

    public async Task<BlobConfirmation> ConfirmAsync(BlobHash hash, DateTimeOffset at, CancellationToken ct, long? verifiedSize = null)
    {
        Transactions.RequireTransaction(db, nameof(ConfirmAsync));
        var key = hash.Value;
        var when = at.ToUniversalTime();
        var row = await LockRowAsync(key, ct);
        if (row is null || row.State == BlobState.Deleting)
            return BlobConfirmation.Unavailable; // never inserts
        await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.blobs SET "State" = 'Present', "StoredAt" = COALESCE("StoredAt", {when}), "OrphanedAt" = NULL, "Size" = COALESCE({verifiedSize}, "Size") WHERE "Hash" = {key}::char(64)
            """, ct);
        return BlobConfirmation.Confirmed;
    }

    public async Task AddReferenceAsync(BlobHash hash, CancellationToken ct)
    {
        var key = hash.Value;
        var changed = await db.Database.ExecuteSqlAsync(
            $"UPDATE storage.blobs SET \"RefCount\" = \"RefCount\" + 1, \"OrphanedAt\" = NULL WHERE \"Hash\" = {key}::char(64)", ct);
        if (changed == 0) throw new InvalidOperationException($"Blob {key} has no row: reserve and confirm it before referencing it.");
    }

    public async Task RemoveReferenceAsync(BlobHash hash, CancellationToken ct)
    {
        var key = hash.Value;
        await db.Database.ExecuteSqlAsync(
            $"UPDATE storage.blobs SET \"RefCount\" = GREATEST(\"RefCount\" - 1, 0) WHERE \"Hash\" = {key}::char(64)", ct);
    }

    // ---- garbage collection (issue 0063, storage.md 6.9) ----

    /// <summary>How many hashes a listing reads per query: the listings page by hash so that nothing stays open while the caller works.</summary>
    private const int ListPageSize = 500;

    public async Task<long> CountReferencesAsync(BlobHash hash, CancellationToken ct)
    {
        var counts = await CountByHashAsync([hash.Value], ct);
        return counts.GetValueOrDefault(hash.Value);
    }

    public async Task<MarkBatch> MarkAsync(BlobHash? after, int batchSize, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null)
    {
        Transactions.RequireTransaction(db, nameof(MarkAsync));
        // One statement locks the batch in hash order (section 6.4); only Present rows: a Pending one has no references and no mark.
        var rows = await RawSql.QueryAsync(db, """
            SELECT "Hash", "RefCount", "OrphanedAt" FROM storage.blobs
            WHERE "State" = 'Present' AND "Hash" > @after::char(64) ORDER BY "Hash" LIMIT @n FOR UPDATE
            """, r => (Hash: r.GetString(0), RefCount: r.GetInt64(1), OrphanedAt: r.IsDBNull(2) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(2)), ct,
            ("@after", after?.Value ?? ""), ("@n", batchSize));
        if (rows.Count == 0)
            return new MarkBatch(null, 0, 0, 0, 0);
        await hook.AfterLockAsync(StorageLockPoints.Blobs, string.Join(',', rows.Select(r => r.Hash)), ct);

        var counts = await CountByHashAsync(rows.Select(r => r.Hash).ToArray(), ct);
        int marked = 0, unmarked = 0, drift = 0;
        foreach (var r in rows)
        {
            var versions = counts.GetValueOrDefault(r.Hash);
            var referenced = versions > 0 || (isHeld is not null && await isHeld(new BlobHash(r.Hash), ct));
            var key = r.Hash;
            if (r.RefCount != versions)
            {
                await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"RefCount\" = {versions} WHERE \"Hash\" = {key}::char(64)", ct);
                drift++;
            }
            if (!referenced && r.OrphanedAt is null)
            {
                var when = now.ToUniversalTime();
                await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = {when} WHERE \"Hash\" = {key}::char(64)", ct);
                marked++;
            }
            else if (referenced && r.OrphanedAt is not null)
            {
                await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = NULL WHERE \"Hash\" = {key}::char(64)", ct);
                unmarked++;
            }
        }
        return new MarkBatch(new BlobHash(rows[^1].Hash), rows.Count, marked, unmarked, drift);
    }

    /// <summary>
    /// The only place that counts the references of Blobs (mark and sweep both come here). A reference is a <c>FileVersion</c> or a
    /// <c>Thumbnail.ThumbBlobHash</c> (issue 0066: a WebP in use is never collected); the holds of <c>IBlobHoldProvider</c> are added by the caller.
    /// </summary>
    private async Task<Dictionary<string, long>> CountByHashAsync(string[] hashes, CancellationToken ct)
    {
        var counts = await RawSql.QueryAsync(db, """
            SELECT h, SUM(c)::bigint FROM (
                SELECT "BlobHash" AS h, COUNT(*) AS c FROM storage.file_versions WHERE "BlobHash" = ANY(@hashes::char(64)[]) GROUP BY "BlobHash"
                UNION ALL
                SELECT "ThumbBlobHash" AS h, COUNT(*) AS c FROM storage.thumbnails WHERE "ThumbBlobHash" = ANY(@hashes::char(64)[]) GROUP BY "ThumbBlobHash"
            ) refs GROUP BY h
            """, r => (Hash: r.GetString(0), Count: r.GetInt64(1)), ct, ("@hashes", hashes));
        return counts.ToDictionary(c => c.Hash, c => c.Count);
    }

    /// <summary>
    /// The thumbnails and the task of a Blob that is going away (issue 0066). Called with the row of the Blob locked, before it is marked <c>Deleting</c> or
    /// deleted, so no foreign key keeps the row and nobody sees a thumbnail of a Blob that is gone. The WebPs stay: they lose their reference here and the next
    /// mark finds them unreferenced (their <c>RefCount</c> is corrected then, as any drift).
    /// </summary>
    private async Task DeleteThumbnailsOfAsync(string key, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.thumbnails WHERE \"BlobHash\" = {key}::char(64)", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.thumbnail_tasks WHERE \"BlobHash\" = {key}::char(64)", ct);
    }

    /// <summary>The hashes of a query that returns them in order, read page by page (keyset on the hash) so that the caller may delete rows meanwhile.</summary>
    private async IAsyncEnumerable<BlobHash> ListPagedAsync(string sql, DateTimeOffset limit, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var after = "";
        while (true)
        {
            var page = await RawSql.QueryAsync(db, sql, r => r.GetString(0), ct, ("@limit", limit), ("@after", after), ("@n", ListPageSize));
            foreach (var hash in page)
                yield return new BlobHash(hash);
            if (page.Count < ListPageSize)
                yield break;
            after = page[^1];
        }
    }

    public IAsyncEnumerable<BlobHash> ListSweepCandidatesAsync(DateTimeOffset orphanedBefore, CancellationToken ct) =>
        ListPagedAsync("""
            SELECT "Hash" FROM storage.blobs WHERE "State" = 'Present' AND "OrphanedAt" <= @limit AND "Hash" > @after::char(64) ORDER BY "Hash" LIMIT @n
            """, orphanedBefore, ct);

    public IAsyncEnumerable<BlobHash> ListStalledDeletionsAsync(DateTimeOffset deletingBefore, CancellationToken ct) =>
        ListPagedAsync("""
            SELECT "Hash" FROM storage.blobs WHERE "State" = 'Deleting' AND "DeletingSince" <= @limit AND "Hash" > @after::char(64) ORDER BY "Hash" LIMIT @n
            """, deletingBefore, ct);

    public IAsyncEnumerable<BlobHash> ListAbandonedReservationsAsync(DateTimeOffset reservedBefore, CancellationToken ct) =>
        ListPagedAsync("""
            SELECT "Hash" FROM storage.blobs WHERE "State" = 'Pending' AND "ReservedAt" <= @limit AND "Hash" > @after::char(64) ORDER BY "Hash" LIMIT @n
            """, reservedBefore, ct);

    public IAsyncEnumerable<BlobHash> ListStrayCandidatesAsync(DateTimeOffset seenBefore, CancellationToken ct) =>
        ListPagedAsync("""
            SELECT "Hash" FROM storage.stray_objects WHERE "FirstSeenAt" <= @limit AND "Hash" > @after::char(64) ORDER BY "Hash" LIMIT @n
            """, seenBefore, ct);

    public async Task<bool> TryBeginDeleteAsync(BlobHash hash, DateTimeOffset orphanedBefore, DateTimeOffset now, CancellationToken ct, BlobHeldCheck? isHeld = null)
    {
        Transactions.RequireTransaction(db, nameof(TryBeginDeleteAsync));
        var key = hash.Value;
        var row = await LockRowAsync(key, ct);
        if (row is null || row.State != BlobState.Present)
            return false;

        // Under the lock of the row nobody can reference it: count again, do not trust the mark of an earlier transaction.
        var versions = await CountReferencesAsync(hash, ct);
        if (row.RefCount != versions)
            await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"RefCount\" = {versions} WHERE \"Hash\" = {key}::char(64)", ct);
        if (versions > 0 || (isHeld is not null && await isHeld(hash, ct)))
        {
            if (row.OrphanedAt is not null)
                await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"OrphanedAt\" = NULL WHERE \"Hash\" = {key}::char(64)", ct);
            return false;
        }
        if (row.OrphanedAt is null || row.OrphanedAt > orphanedBefore)
            return false;

        var when = now.ToUniversalTime();
        await DeleteThumbnailsOfAsync(key, ct);
        await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = {when} WHERE \"Hash\" = {key}::char(64)", ct);
        return true;
    }

    public async Task<bool> TryBeginDeleteAbandonedAsync(BlobHash hash, DateTimeOffset reservedBefore, DateTimeOffset now, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(TryBeginDeleteAbandonedAsync));
        var key = hash.Value;
        var row = await LockRowAsync(key, ct);
        if (row is null || row.State != BlobState.Pending || row.ReservedAt > reservedBefore)
            return false;
        var when = now.ToUniversalTime();
        await db.Database.ExecuteSqlAsync($"UPDATE storage.blobs SET \"State\" = 'Deleting', \"DeletingSince\" = {when} WHERE \"Hash\" = {key}::char(64)", ct);
        return true;
    }

    public async Task CompleteDeleteAsync(BlobHash hash, CancellationToken ct)
    {
        var key = hash.Value;
        // A registration that slipped past the sweep would keep the row through its foreign key and stall the collector for good: its thumbnails go too.
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.thumbnails WHERE \"BlobHash\" IN (SELECT \"Hash\" FROM storage.blobs WHERE \"Hash\" = {key}::char(64) AND \"State\" = 'Deleting')", ct);
        // A task queued after the sweep began (the insert waited for the lock) would keep the row through its foreign key: remove it first, only if the row is Deleting.
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.thumbnail_tasks WHERE \"BlobHash\" IN (SELECT \"Hash\" FROM storage.blobs WHERE \"Hash\" = {key}::char(64) AND \"State\" = 'Deleting')", ct);
        // Only a Deleting row goes: a stale caller can never remove a row that was reserved again.
        await db.Database.ExecuteSqlAsync($"DELETE FROM storage.blobs WHERE \"Hash\" = {key}::char(64) AND \"State\" = 'Deleting'", ct);
    }

    public async Task<int> RecordStraysAsync(IReadOnlyCollection<BlobHash> hashes, DateTimeOffset now, CancellationToken ct)
    {
        if (hashes.Count == 0)
            return 0;
        var keys = hashes.Select(h => h.Value).Distinct().ToArray();
        var when = now.ToUniversalTime();
        return await db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.stray_objects ("Hash", "FirstSeenAt")
            SELECT h, {when} FROM unnest({keys}::char(64)[]) AS h
            WHERE NOT EXISTS (SELECT 1 FROM storage.blobs b WHERE b."Hash" = h)
            ON CONFLICT ("Hash") DO NOTHING
            """, ct);
    }

    public async Task<bool> TryClaimStrayAsync(BlobHash hash, DateTimeOffset seenBefore, DateTimeOffset now, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(TryClaimStrayAsync));
        var key = hash.Value;
        var when = now.ToUniversalTime();
        // Order of section 6.4: the row of blobs first, then the note. The insert is atomic with respect to a writer that reserves the same hash:
        // whoever comes second finds the row of the first.
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.blobs ("Hash", "Size", "ReservedAt", "RefCount", "State", "DeletingSince") VALUES ({key}, 0, {when}, 0, 'Deleting', {when})
            ON CONFLICT ("Hash") DO NOTHING
            """, ct);
        var noted = await RawSql.QueryAsync(db, """
            DELETE FROM storage.stray_objects WHERE "Hash" = @hash::char(64) AND "FirstSeenAt" <= @seenBefore RETURNING 1
            """, r => r.GetInt32(0), ct, ("@hash", key), ("@seenBefore", seenBefore));
        if (inserted == 1 && noted.Count == 0)
        {
            // The note was not there or not old enough: the row inserted a moment ago (still ours, nobody else can have used it) goes away.
            await db.Database.ExecuteSqlAsync($"DELETE FROM storage.blobs WHERE \"Hash\" = {key}::char(64) AND \"State\" = 'Deleting'", ct);
            return false;
        }
        return inserted == 1;
    }
}

internal sealed class UsageCounterStore(StorageDbContext db, IStorageLockHook hook) : IUsageCounterStore
{
    public async Task<UsageSnapshot> GetAsync(UsageScope scope, CancellationToken ct)
    {
        var type = scope.Type;
        var id = scope.Id;
        var r = await db.UsageCounters.AsNoTracking().FirstOrDefaultAsync(c => c.ScopeType == type && c.ScopeId == id, ct);
        return new UsageSnapshot(scope, r?.UsedBytes ?? 0, r?.WarnedThreshold, r?.ReservedBytes ?? 0);
    }

    private Task EnsureRowAsync(UsageScope scope, CancellationToken ct)
    {
        var type = scope.Type.ToString();
        var id = scope.Id;
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO storage.usage_counters ("ScopeType", "ScopeId", "UsedBytes") VALUES ({type}, {id}, 0) ON CONFLICT DO NOTHING
            """, ct);
    }

    public async Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, CancellationToken ct)
    {
        if (delta < 0) return await SubtractAsync(scope, -delta, ct);
        await EnsureRowAsync(scope, ct);
        var type = scope.Type.ToString();
        var id = scope.Id;
        // One atomic conditional UPDATE: a concurrent writer makes this one wait for the row and re-evaluate the condition.
        var after = await RawSql.QueryAsync(db, """
            UPDATE storage.usage_counters SET "UsedBytes" = "UsedBytes" + @delta
            WHERE "ScopeType" = @type AND "ScopeId" = @id AND (@quota::bigint IS NULL OR "UsedBytes" + "ReservedBytes" + @delta <= @quota::bigint)
            RETURNING "UsedBytes"
            """, r => r.GetInt64(0), ct, ("delta", delta), ("type", type), ("id", id), ("quota", quota));
        await hook.AfterLockAsync(StorageLockPoints.Counter, $"{type}:{id:D}", ct);
        if (after.Count == 1)
            return new UsageChange(scope, false, after[0] - delta, after[0]);
        var current = (await GetAsync(scope, ct)).UsedBytes;
        return new UsageChange(scope, true, current, current);
    }

    public async Task<UsageChange> TryAddAsync(UsageScope scope, long delta, long? quota, long consumedReserved, CancellationToken ct)
    {
        if (consumedReserved <= 0) return await TryAddAsync(scope, delta, quota, ct);
        await EnsureRowAsync(scope, ct);
        var type = scope.Type.ToString();
        var id = scope.Id;
        // One UPDATE: the reservation is consumed and only the excess over it must fit (Q80: a quota lowered after reserving does not reject what was reserved).
        var after = await RawSql.QueryAsync(db, """
            UPDATE storage.usage_counters SET "UsedBytes" = GREATEST(0, "UsedBytes" + @delta), "ReservedBytes" = GREATEST(0, "ReservedBytes" - @consumed)
            WHERE "ScopeType" = @type AND "ScopeId" = @id AND (@quota::bigint IS NULL OR @delta - @consumed <= 0
                OR "UsedBytes" + "ReservedBytes" + (@delta - @consumed) <= @quota::bigint)
            RETURNING "UsedBytes"
            """, r => r.GetInt64(0), ct, ("delta", delta), ("consumed", consumedReserved), ("type", type), ("id", id), ("quota", quota));
        await hook.AfterLockAsync(StorageLockPoints.Counter, $"{type}:{id:D}", ct);
        if (after.Count == 1)
            return new UsageChange(scope, false, Math.Max(0, after[0] - delta), after[0]);
        var current = (await GetAsync(scope, ct)).UsedBytes;
        return new UsageChange(scope, true, current, current);
    }

    public async Task LockAsync(IReadOnlyList<UsageScope> scopes, bool createMissing, CancellationToken ct)
    {
        Transactions.RequireTransaction(db, nameof(LockAsync));
        foreach (var scope in scopes)
        {
            if (createMissing)
                await EnsureRowAsync(scope, ct);
            var type = scope.Type.ToString();
            var id = scope.Id;
            await db.Database.SqlQuery<long>($"""
                SELECT "UsedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = {type} AND "ScopeId" = {id} FOR UPDATE
                """).ToListAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.Counter, $"{type}:{id:D}", ct);
        }
    }

    public async Task AdjustReservedAsync(UsageScope scope, long delta, CancellationToken ct)
    {
        var type = scope.Type.ToString();
        var id = scope.Id;
        await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.usage_counters SET "ReservedBytes" = GREATEST(0, "ReservedBytes" + {delta}) WHERE "ScopeType" = {type} AND "ScopeId" = {id}
            """, ct);
    }

    public Task<UsageChange> SubtractAsync(UsageScope scope, long delta, CancellationToken ct) =>
        Transactions.AtomicAsync(db, async () =>
        {
            await EnsureRowAsync(scope, ct);
            var type = scope.Type.ToString();
            var id = scope.Id;
            var before = await db.Database.SqlQuery<long>($"""
                SELECT "UsedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = {type} AND "ScopeId" = {id} FOR UPDATE
                """).SingleAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.Counter, $"{type}:{id:D}", ct);
            var after = Math.Max(0, before - delta);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.usage_counters SET "UsedBytes" = {after} WHERE "ScopeType" = {type} AND "ScopeId" = {id}
                """, ct);
            return new UsageChange(scope, false, before, after);
        }, ct);

    public async Task<bool> SetWarnedAsync(UsageScope scope, int? threshold, CancellationToken ct)
    {
        await EnsureRowAsync(scope, ct);
        var type = scope.Type.ToString();
        var id = scope.Id;
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE storage.usage_counters SET "WarnedThreshold" = {threshold} WHERE "ScopeType" = {type} AND "ScopeId" = {id} AND "WarnedThreshold" IS DISTINCT FROM {threshold}
            """, ct);
        return changed == 1;
    }

    public async Task<IReadOnlyList<UsageScope>> ListScopesAsync(CancellationToken ct)
    {
        var rows = await db.UsageCounters.AsNoTracking().OrderBy(c => c.ScopeType).ThenBy(c => c.ScopeId).Select(c => new { c.ScopeType, c.ScopeId }).ToListAsync(ct);
        return rows.Select(r => new UsageScope(r.ScopeType, r.ScopeId)).ToList();
    }

    public async Task<long> RecomputeReservedAsync(UsageScope scope, CancellationToken ct)
    {
        var type = scope.Type.ToString();
        var id = scope.Id;
        var previous = await db.Database.SqlQuery<long>($"""
            SELECT "ReservedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = {type} AND "ScopeId" = {id}
            """).ToListAsync(ct);
        if (previous.Count == 0)
            return 0;
        var actual = scope.Type == QuotaScope.Space
            ? await db.Database.SqlQuery<long>($"""
                SELECT COALESCE(SUM("RemainingBytes"), 0)::bigint AS "Value" FROM storage.quota_reservations WHERE "State" = 'Active' AND "SpaceId" = {id}
                """).SingleAsync(ct)
            : await db.Database.SqlQuery<long>($"""
                SELECT COALESCE(SUM("RemainingBytes"), 0)::bigint AS "Value" FROM storage.quota_reservations WHERE "State" = 'Active' AND "UserId" = {id}
                """).SingleAsync(ct);
        if (actual != previous[0])
            await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.usage_counters SET "ReservedBytes" = {actual} WHERE "ScopeType" = {type} AND "ScopeId" = {id}
                """, ct);
        return actual - previous[0];
    }

    public Task<long> RecomputeAsync(UsageScope scope, CancellationToken ct) =>
        Transactions.AtomicAsync(db, async () =>
        {
            if (scope.Type == QuotaScope.Space)
            {
                // A Space that is gone (issue 0068) has no counter to correct: recreating its row would leave an orphan.
                var spaceId = scope.Id;
                var exists = await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM storage.spaces WHERE "Id" = {spaceId} FOR SHARE""").ToListAsync(ct);
                if (exists.Count == 0)
                    return 0L;
            }
            await EnsureRowAsync(scope, ct);
            var type = scope.Type.ToString();
            var id = scope.Id;
            var previous = await db.Database.SqlQuery<long>($"""
                SELECT "UsedBytes" AS "Value" FROM storage.usage_counters WHERE "ScopeType" = {type} AND "ScopeId" = {id} FOR UPDATE
                """).SingleAsync(ct);
            await hook.AfterLockAsync(StorageLockPoints.Counter, $"{type}:{id:D}", ct);
            var actual = scope.Type == QuotaScope.Space
                ? await db.Database.SqlQuery<long>($"""
                    SELECT COALESCE(SUM(v."Size"), 0)::bigint AS "Value" FROM storage.file_versions v
                    JOIN storage.nodes n ON n."Id" = v."NodeId" WHERE n."SpaceId" = {id}
                    """).SingleAsync(ct)
                : await db.Database.SqlQuery<long>($"""
                    SELECT COALESCE(SUM(v."Size"), 0)::bigint AS "Value" FROM storage.file_versions v WHERE v."UploadedByUserId" = {id}
                    """).SingleAsync(ct);
            await db.Database.ExecuteSqlAsync($"""
                UPDATE storage.usage_counters SET "UsedBytes" = {actual} WHERE "ScopeType" = {type} AND "ScopeId" = {id}
                """, ct);
            return actual - previous;
        }, ct);
}
