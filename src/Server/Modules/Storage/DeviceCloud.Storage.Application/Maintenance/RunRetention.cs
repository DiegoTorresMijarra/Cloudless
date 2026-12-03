using System.Globalization;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Storage.Application.Nodes;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>What a retention pass did. <see cref="Batches"/> counts every transaction tried, <see cref="FailedBatches"/> those that were rolled back.</summary>
public sealed record RetentionResult(int VersionsPurged, int FilesAffected, long BytesFreed, int Batches, int FailedBatches, string? Interruption = null, Exception? Error = null);

/// <summary>
/// Retention of storage.md 6.8: purges the non-current Versions that the effective policy of each active File no longer keeps. The list of
/// candidates is a hint read without locks; each batch locks its Files, decides again with <see cref="RetentionEvaluator"/> and deletes in one short
/// transaction, with the lock order of 6.4 (Nodes in Id order, Blobs in hash order, counters). The current Version is never purged.
/// </summary>
public sealed class RunRetention(
    INodeRepository nodes,
    ISpaceRepository spaces,
    IFileVersionRepository versions,
    INodeVersioningOverrideRepository overrides,
    IBlobIndex blobs,
    IUsageCounterStore counters,
    IUserQuotaRepository userQuotas,
    IStorageUnitOfWork unitOfWork,
    IAuditLog audit,
    IStorageEventPublisher events,
    TimeProvider time)
{
    private readonly VersionWriter _writer = new(nodes, spaces, versions, overrides, blobs, counters, userQuotas, unitOfWork, audit, events, time);

    /// <summary>How many candidate Versions each transaction looks at (the Files of one page are locked together).</summary>
    public int BatchSize { get; init; } = 200;

    public async Task<RetentionResult> ExecuteAsync(CancellationToken ct)
    {
        var purged = 0;
        var files = 0;
        long bytes = 0;
        var batches = 0;
        var failed = 0;
        NodeId? cursor = null;

        string? interruption = null;
        Exception? error = null;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await versions.ListRetentionCandidatesAsync(time.GetUtcNow(), BatchSize, cursor, ct);
                if (page.Count == 0)
                    break;
                cursor = page[^1].FileId;
                batches++;

                var fileIds = page.Select(c => c.FileId).Distinct().ToList();
                var outcomes = new List<BatchOutcome>();
                var result = await TryBatchAsync(fileIds, outcomes, ct);
                if (result == BatchResult.SpaceDeleting && fileIds.Count > 1)
                {
                    // A Space that went Deleting between the list and the lock must not take the Files of the others with it: one transaction per File.
                    foreach (var fileId in fileIds)
                        if (await TryBatchAsync([fileId], outcomes, ct) == BatchResult.Failed)
                            failed++;
                }
                else if (result == BatchResult.Failed)
                    failed++;

                foreach (var outcome in outcomes)
                {
                    purged += outcome.Purged.Count;
                    files += outcome.Purged.Select(p => p.File.Id).Distinct().Count();
                    bytes += outcome.Purged.Sum(p => p.Version.Size);
                    // The batch is committed: its events go out whatever happens to the pass.
                    await PublishAsync(outcome, CancellationToken.None);
                }
            }
        }
        catch (Exception e)
        {
            // Cancelled or broken between batches: what was committed stays purged, so it is reported (audit, stats) and not lost with the exception.
            interruption = ct.IsCancellationRequested ? "cancelled" : "unexpected";
            error = e is OperationCanceledException ? null : e;
        }

        if (purged > 0 || failed > 0)
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), AuditPrincipal.System, StorageAuditActions.RetentionApplied,
                failed == 0 && interruption is null ? AuditOutcome.Succeeded : AuditOutcome.Failed, null, null, new Dictionary<string, string>
                {
                    ["purged"] = purged.ToString(CultureInfo.InvariantCulture),
                    ["files"] = files.ToString(CultureInfo.InvariantCulture),
                    ["bytesFreed"] = bytes.ToString(CultureInfo.InvariantCulture),
                    ["batches"] = batches.ToString(CultureInfo.InvariantCulture),
                    ["failedBatches"] = failed.ToString(CultureInfo.InvariantCulture),
                    ["interruption"] = interruption ?? "none",
                }, null), CancellationToken.None);

        return new RetentionResult(purged, files, bytes, batches, failed, interruption, error);
    }

    private enum BatchResult { Done, SpaceDeleting, Failed }

    /// <summary>One transaction. A Space that is being deleted takes its Versions with it (issue 0068): it is not a failure. Any other error is, and the next pass retries it.</summary>
    private async Task<BatchResult> TryBatchAsync(IReadOnlyList<NodeId> fileIds, List<BatchOutcome> outcomes, CancellationToken ct)
    {
        try
        {
            outcomes.Add(await unitOfWork.ExecuteAsync(token => PurgeBatchAsync(fileIds, time.GetUtcNow(), token), ct));
            return BatchResult.Done;
        }
        catch (StorageDomainException e) when (e.Code == StorageErrorCodes.SpaceDeleting)
        {
            return BatchResult.SpaceDeleting;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One batch that fails (a deadlock after the retries, a connection that dropped) leaves the others to run.
            return BatchResult.Failed;
        }
    }

    private sealed record PurgedVersion(Node File, FileVersion Version, IReadOnlyList<Guid> AncestorIds);

    private sealed record BatchOutcome(IReadOnlyList<PurgedVersion> Purged, IReadOnlyList<QuotaThresholdReached> Warnings);

    private async Task<BatchOutcome> PurgeBatchAsync(IReadOnlyList<NodeId> fileIds, DateTimeOffset now, CancellationToken ct)
    {
        // Level 3 of 6.4: the Nodes of the Files in Id order, FOR NO KEY UPDATE like a commit of a Version (N1).
        var locked = await nodes.LockNodesInOrderAsync(fileIds.Select(id => new NodeLockRequest(id, NodeLockMode.Update)).ToList(), ct);

        // Under the lock the hint is worthless: a File that is gone, in the trash or no longer a File is skipped, and what to purge is decided again.
        var decided = new List<(Node File, FileVersion Version)>();
        foreach (var file in locked.Where(n => n.Kind == NodeKind.File && n.State == NodeState.Active))
        {
            var policy = await _writer.EffectivePolicyAsync(file, ct);
            var all = await versions.ListAsync(file.Id, ct);
            decided.AddRange(RetentionEvaluator.Purgeable(all, policy, now).Select(v => (file, v)));
        }
        if (decided.Count == 0)
            return new BatchOutcome([], []);

        // Level 4: the Blobs in hash order, once for the whole batch.
        await blobs.LockManyAsync(decided.Select(d => d.Version.BlobHash).Distinct().ToList(), ct);

        // N5 of 6.14: counters and references only for the rows this call really deleted.
        var deleted = new List<(Node File, FileVersion Version)>();
        foreach (var item in decided)
        {
            if (!await versions.TryDeleteAsync(item.Version.Id, ct))
                continue;
            await blobs.RemoveReferenceAsync(item.Version.BlobHash, ct);
            deleted.Add(item);
        }
        if (deleted.Count == 0)
            return new BatchOutcome([], []);

        // Level 5: counters by (type, id): every Space first, in Id order, then the users in Id order.
        var warnings = new List<QuotaThresholdReached>();
        foreach (var space in deleted.GroupBy(d => d.File.SpaceId).OrderBy(g => g.Key.Value.ToString("D"), StringComparer.Ordinal))
            warnings.AddRange(await _writer.ApplyUsageAsync(space.Key, new UsagePlan(-space.Sum(d => d.Version.Size), []), 0, ct));
        var users = deleted.GroupBy(d => d.Version.UploadedByUserId)
            .Select(g => new UserUsageDelta(g.Key, -g.Sum(d => d.Version.Size))).ToList();
        warnings.AddRange(await _writer.ApplyUsageAsync(deleted[0].File.SpaceId, new UsagePlan(0, users), 0, ct));

        var ancestors = new Dictionary<NodeId, IReadOnlyList<Guid>>();
        foreach (var file in deleted.Select(d => d.File).DistinctBy(f => f.Id))
            ancestors[file.Id] = await _writer.AncestorIdsAsync(file, ct);

        return new BatchOutcome(deleted.Select(d => new PurgedVersion(d.File, d.Version, ancestors[d.File.Id])).ToList(), warnings);
    }

    private async Task PublishAsync(BatchOutcome outcome, CancellationToken ct)
    {
        // After the commit. A subscriber that fails must not undo or stop anything: the Versions are already purged.
        foreach (var p in outcome.Purged)
            await TryPublishAsync(new FileVersionPurged(p.Version.Id.Value, p.File.Id.Value, p.File.SpaceId.Value, p.Version.BlobHash.Value,
                FilePurgeReason.Retention, p.AncestorIds, p.File.Name.Value, false), ct);
        foreach (var warning in outcome.Warnings)
            await TryPublishAsync(warning, ct);
    }

    private async Task TryPublishAsync(IStorageEvent @event, CancellationToken ct)
    {
        try
        {
            await events.PublishAsync(@event, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Best effort, like the rest of the events published after a commit.
        }
    }
}
