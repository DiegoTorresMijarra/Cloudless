using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application;

/// <summary>Implementation of <see cref="IIngestUploads"/>. Every call is one short transaction; locks are taken in UploadId order (ingest.md 6.6).</summary>
public sealed class IngestUploadsService(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, TimeProvider time) : IIngestUploads
{
    public async Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grants);
        if (grants.Count == 0) return [];
        if (ready && grants.Any(g => g.QuotaReservationId is null))
            throw new ArgumentException("Every grant of a ready registration needs its reservation.", nameof(grants));
        if (grants.GroupBy(g => (g.CorrelationId, g.GrantKey)).Any(x => x.Count() > 1))
            throw new ArgumentException("A (CorrelationId, GrantKey) pair appears twice in the same call.", nameof(grants));

        var now = time.GetUtcNow();
        return await unitOfWork.ExecuteAsync(async token =>
        {
            var entities = grants.Select(g => Upload.Register(new NewUpload(
                UploadId.New(), new DeviceId(g.DeviceId), new UserId(g.UserId), new CorrelationId(g.CorrelationId), g.GrantKey,
                new NodeId(g.BaseNodeId), g.RelativeDirectory, g.FileName, g.NodePath, g.Sha256, g.Size, g.SourceMTime,
                g.QuotaReservationId is { } r ? new QuotaReservationId(r) : null, g.ReservedShareBytes, ready, now))).ToList();
            var stored = await uploads.AddManyAsync(entities, token);
            return (IReadOnlyList<RegisteredUpload>)stored.Select(u => new RegisteredUpload(u.GrantKey, u.Id.Value)).ToList();
        }, ct);
    }

    public Task<int> ActivateAsync(Guid correlationId, Guid? quotaReservationId, CancellationToken ct)
    {
        if (quotaReservationId is null) return Task.FromResult(0);
        var now = time.GetUtcNow();
        return unitOfWork.ExecuteAsync(
            token => uploads.ActivateAsync(new CorrelationId(correlationId), new QuotaReservationId(quotaReservationId.Value), now, token), ct);
    }

    public async Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (count, keys) = await unitOfWork.ExecuteAsync(async token =>
        {
            var open = await uploads.ListNonTerminalAsync(new CorrelationId(correlationId), token);
            return await CancelLockedAsync(open.Select(u => u.Id).OrderBy(i => i.Value, StringComparer.Ordinal).ToList(), reason, now, token);
        }, ct);
        await DeleteStagingAsync(keys, ct);
        return count;
    }

    public async Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(uploadIds);
        var ids = uploadIds.Distinct(StringComparer.Ordinal).OrderBy(i => i, StringComparer.Ordinal).Select(i => new UploadId(i)).ToList();
        var now = time.GetUtcNow();
        var (count, keys) = await unitOfWork.ExecuteAsync(token => CancelLockedAsync(ids, reason, now, token), ct);
        await DeleteStagingAsync(keys, ct);
        return count;
    }

    private async Task<(int Count, IReadOnlyList<string> StagingKeys)> CancelLockedAsync(
        IReadOnlyList<UploadId> ids, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var count = 0;
        var keys = new List<string>();
        foreach (var id in ids)
        {
            var upload = await uploads.LockAsync(id, ct);
            if (upload is null) continue;
            var key = upload.StagingKey;
            switch (upload.Cancel(reason, now))
            {
                case CancelOutcome.Cancelled:
                    count++;
                    if (key is { } k) keys.Add(k.Value);
                    break;
                case CancelOutcome.CancelRequested:
                    count++;
                    break;
                default:
                    continue;
            }
            await uploads.UpdateAsync(upload, ct);
        }
        return (count, keys);
    }

    /// <summary>Staging is deleted after the transaction: a rollback must not lose data. A leftover file is cleaned by the orphan sweep.</summary>
    private async Task DeleteStagingAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        foreach (var key in keys) await staging.DeleteAsync(key, ct);
    }
}

public sealed class IngestQueriesService(IUploadRepository uploads) : IIngestQueries
{
    public async Task<UploadStatus?> GetAsync(string uploadId, CancellationToken ct) =>
        await uploads.GetAsync(new UploadId(uploadId), ct) is { } u ? ToStatus(u) : null;

    public async Task<IReadOnlyList<UploadStatus>> GetManyAsync(IReadOnlyCollection<string> uploadIds, CancellationToken ct)
    {
        var result = new List<UploadStatus>(uploadIds.Count);
        foreach (var id in uploadIds.Distinct(StringComparer.Ordinal))
            if (await uploads.GetAsync(new UploadId(id), ct) is { } u)
                result.Add(ToStatus(u));
        return result;
    }

    public async Task<DateTimeOffset?> GetLastActivityAsync(Guid correlationId, CancellationToken ct) =>
        await uploads.GetLastActivityAsync(new CorrelationId(correlationId), ct);

    private static UploadStatus ToStatus(Upload u) => new(
        u.Id.Value, u.CorrelationId.Value, u.GrantKey, u.State.ToString(), u.Offset, u.Size,
        u.Result?.ToString(), u.VersionId, u.NodeId?.Value, u.FailureCode, u.CancelReason, u.CancelRequested);
}
