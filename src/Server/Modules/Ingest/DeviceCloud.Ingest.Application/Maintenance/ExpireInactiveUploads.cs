using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application.Maintenance;

/// <summary>Issue 0124 (ingest.md 6.7): expires inactive resources, fails stalled uploads, recovers expired leases and cancels forgotten grants.</summary>
/// <remarks>
/// Every upload is handled in its own transaction: it is locked (<c>FOR UPDATE</c>), the condition is checked again on the locked row (a PATCH that
/// got there first has moved <c>LastActivityAt</c>) and only then does it change. The staging file is deleted after the commit and an
/// <c>UploadFailed</c> event is published for each failure; each step is idempotent, so an interrupted pass is finished by the next one.
/// </remarks>
public sealed class ExpireInactiveUploads(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, IIngestEventPublisher events,
    IIngestSettings settings, TimeProvider clock)
{
    public const string ReturnedToReady = "returnedToReady";
    public const string Failed = "failed";
    public const string LeasesRecovered = "leasesRecovered";
    public const string GrantsExpired = "grantsExpired";
    public const string Errors = "errors";

    private sealed record Change(string Counter, StagingKey? DeleteStaging, string? FailureCode, Upload Snapshot);

    public async Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken ct)
    {
        var stats = new Dictionary<string, int>
        {
            [ReturnedToReady] = 0, [Failed] = 0, [LeasesRecovered] = 0, [GrantsExpired] = 0, [Errors] = 0,
        };
        var now = clock.GetUtcNow();
        var current = settings.Current;

        var inactive = await CollectAsync(uploads.ListInactiveAsync(now - current.UploadInactivityExpiry, ct), ct);
        var stalled = await CollectAsync(uploads.ListStalledFinalizationsAsync(now, ct), ct);
        var unstarted = await CollectAsync(uploads.ListUnstartedAsync(now - Min(current.UploadGrantMaxAge, current.InteractiveGrantMaxAge), ct), ct);

        foreach (var id in inactive)
            await HandleAsync(stats, token => ExpireInactivityAsync(id, current.UploadInactivityExpiry, token), ct);
        foreach (var id in stalled)
            await HandleAsync(stats, token => RecoverLeaseAsync(id, token), ct);
        foreach (var id in unstarted)
            await HandleAsync(stats, token => ExpireGrantAsync(id, current, token), ct);
        return stats;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static async Task<List<UploadId>> CollectAsync(IAsyncEnumerable<Upload> source, CancellationToken ct)
    {
        var ids = new List<UploadId>();
        await foreach (var upload in source.WithCancellation(ct)) ids.Add(upload.Id);
        return ids;
    }

    /// <summary>A failure of one upload counts as an error of the element and the pass goes on; only the caller's cancellation stops it.</summary>
    private async Task HandleAsync(Dictionary<string, int> stats, Func<CancellationToken, Task<Change?>> work, CancellationToken ct)
    {
        try
        {
            var change = await work(ct);
            if (change is null) return;
            stats[change.Counter]++;
            if (change.DeleteStaging is { } key) await staging.DeleteAsync(key.Value, ct);
            if (change.FailureCode is { } code)
                await events.PublishAsync(new UploadFailed(change.Snapshot.Id.Value, change.Snapshot.CorrelationId.Value, change.Snapshot.GrantKey, code,
                    change.Snapshot.Kind == UploadKind.Interactive ? IngestUploadKind.Interactive : IngestUploadKind.Backup), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            stats[Errors]++;
        }
    }

    private Task<Change?> ExpireInactivityAsync(UploadId id, TimeSpan expiry, CancellationToken ct) =>
        unitOfWork.ExecuteAsync<Change?>(async token =>
        {
            if (await uploads.LockAsync(id, token) is not { } upload) return null;
            var key = upload.StagingKey;
            var outcome = upload.ExpireInactivity(clock.GetUtcNow(), expiry);
            if (outcome == InactivityOutcome.None) return null;
            await uploads.UpdateAsync(upload, token);
            return outcome == InactivityOutcome.ReturnedToReady
                ? new Change(ReturnedToReady, key, null, upload)
                : new Change(Failed, key, upload.FailureCode, upload);
        }, ct);

    private Task<Change?> RecoverLeaseAsync(UploadId id, CancellationToken ct) =>
        unitOfWork.ExecuteAsync<Change?>(async token =>
        {
            if (await uploads.LockAsync(id, token) is not { } upload) return null;
            if (upload.State != UploadState.Finalizing || upload.StagingKey is not { } key) return null;
            var exists = await StagingExistsAsync(key, token);
            if (upload.RecoverExpiredLease(clock.GetUtcNow(), exists) != Transition.Applied) return null;
            await uploads.UpdateAsync(upload, token);
            return upload.State == UploadState.Failed
                ? new Change(Failed, key, upload.FailureCode, upload)
                : new Change(LeasesRecovered, null, null, upload);
        }, ct);

    private Task<Change?> ExpireGrantAsync(UploadId id, IngestSettingsSnapshot current, CancellationToken ct) =>
        unitOfWork.ExecuteAsync<Change?>(async token =>
        {
            if (await uploads.LockAsync(id, token) is not { } upload) return null;
            var maxAge = upload.Kind == UploadKind.Interactive ? current.InteractiveGrantMaxAge : current.UploadGrantMaxAge;
            if (upload.ExpireGrant(clock.GetUtcNow(), maxAge) != Transition.Applied) return null;
            await uploads.UpdateAsync(upload, token);
            return new Change(GrantsExpired, null, null, upload);
        }, ct);

    private async Task<bool> StagingExistsAsync(StagingKey key, CancellationToken ct)
    {
        try
        {
            await staging.GetLengthAsync(key.Value, ct);
            return true;
        }
        catch (StagingNotFoundException) { return false; }
    }
}

/// <summary>Issue 0124 (ingest.md 6.7): deletes the staging files that no live upload owns and nobody wrote for <c>StagingOrphanAge</c>.</summary>
public sealed class CleanStaging(IUploadRepository uploads, IUploadStagingStore staging, IIngestSettings settings, TimeProvider clock)
{
    public const string Deleted = "deleted";
    public const string Kept = "kept";

    public async Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken ct)
    {
        var deleted = 0;
        var kept = 0;
        var cutoff = clock.GetUtcNow() - settings.Current.StagingOrphanAge;
        foreach (var entry in await staging.ListAsync(ct))
        {
            // The age is checked first (cheap); the row is checked right before deleting, so a resource created meanwhile keeps its file.
            if (entry.LastWriteAt >= cutoff || await uploads.IsStagingKeyLiveAsync(new StagingKey(entry.Key), ct)) { kept++; continue; }
            await staging.DeleteAsync(entry.Key, ct);
            deleted++;
        }
        return new Dictionary<string, int> { [Deleted] = deleted, [Kept] = kept };
    }
}
