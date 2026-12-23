using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>The task queue and the thumbnails over the state of <see cref="GcFakeBlobIndex"/>, with the checks the foreign keys of PostgreSQL make.</summary>
internal sealed class FakeThumbnailRepository(GcFakeBlobIndex index, TimeProvider? time = null) : IThumbnailRepository
{
    public Task<ThumbnailBacklog> CountBacklogAsync(CancellationToken ct) => Task.FromResult(new ThumbnailBacklog(
        index.Tasks.Values.Count(t => t.Status is ThumbnailStatus.Pending or ThumbnailStatus.Processing), index.Tasks.Values.Count(t => t.Status == ThumbnailStatus.Failed)));

    public List<BlobHash> Enqueued { get; } = [];

    public TimeProvider? Time { get; } = time;

    public Task<bool> EnqueueAsync(BlobHash source, DateTimeOffset now, CancellationToken ct)
    {
        Enqueued.Add(source);
        if (!index.Rows.TryGetValue(source, out var row) || row.State != BlobState.Present || index.Tasks.ContainsKey(source))
            return Task.FromResult(false);
        index.Tasks[source] = new ThumbnailTask(source, ThumbnailStatus.Pending, 0, null, null, null, now, now);
        return Task.FromResult(true);
    }

    public Task<ThumbnailTask?> ClaimNextAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        var task = index.Tasks.Values
            .Where(t => (t.Status == ThumbnailStatus.Pending && (t.NextAttemptAt is null || t.NextAttemptAt <= now)) || (t.Status == ThumbnailStatus.Processing && t.LeasedUntil <= now))
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Source.Value, StringComparer.Ordinal).FirstOrDefault();
        if (task is null)
            return Task.FromResult<ThumbnailTask?>(null);
        task = task with { Status = ThumbnailStatus.Processing, Attempts = task.Attempts + 1, LeasedUntil = now + lease, UpdatedAt = now };
        index.Tasks[task.Source] = task;
        return Task.FromResult<ThumbnailTask?>(task);
    }

    private bool Holds(BlobHash source, DateTimeOffset lease) =>
        index.Tasks.TryGetValue(source, out var t) && t.Status == ThumbnailStatus.Processing && t.LeasedUntil == lease;

    public Task<bool> CompleteAsync(BlobHash source, DateTimeOffset lease, IReadOnlyList<Thumbnail> thumbnails, DateTimeOffset now, CancellationToken ct)
    {
        if (!Holds(source, lease))
            return Task.FromResult(false);
        // thumbnails.BlobHash and thumbnails.ThumbBlobHash are foreign keys to blobs; the real statement rolls back as a whole, so check before writing.
        if (!index.Rows.ContainsKey(source) || thumbnails.Any(t => !index.Rows.ContainsKey(t.ThumbBlob)))
            throw new InvalidOperationException("foreign key violation: thumbnails -> blobs");
        index.Tasks[source] = index.Tasks[source] with { Status = ThumbnailStatus.Ready, LeasedUntil = null, NextAttemptAt = null, LastError = null, UpdatedAt = now };
        index.Thumbs.RemoveAll(t => t.Origin == source);
        foreach (var t in thumbnails)
            index.Thumbs.Add((source, t.ThumbBlob));
        return Task.FromResult(true);
    }

    public Task<bool> ReleaseAsync(BlobHash source, DateTimeOffset lease, ThumbnailStatus status, DateTimeOffset? nextAttemptAt, string? error, DateTimeOffset now, CancellationToken ct, bool refundAttempt = false)
    {
        if (!Holds(source, lease))
            return Task.FromResult(false);
        var t = index.Tasks[source];
        index.Tasks[source] = t with { Status = status, NextAttemptAt = nextAttemptAt, LeasedUntil = null, LastError = error, UpdatedAt = now, Attempts = t.Attempts - (refundAttempt ? 1 : 0) };
        return Task.FromResult(true);
    }

    public Task<bool> DiscardAsync(BlobHash source, DateTimeOffset lease, CancellationToken ct) =>
        Task.FromResult(Holds(source, lease) && index.Tasks.Remove(source));

    public Task<ThumbnailTask?> GetTaskAsync(BlobHash source, CancellationToken ct) => Task.FromResult(index.Tasks.GetValueOrDefault(source));

    public Task<Thumbnail?> GetAsync(BlobHash source, ThumbnailSize size, CancellationToken ct) => Task.FromResult<Thumbnail?>(null);
}

/// <summary>Reserve, PUT and confirm in one call, over the fake index and engine.</summary>
internal sealed class FakeIngestion(GcFakeBlobIndex index, GcFakeBlobStore store, TimeProvider time) : IStorageIngestion
{
    public Task<CommitVersionResult.Created?> FindCommittedVersionAsync(string idempotencyKey, bool makeCurrent, CancellationToken ct) => Task.FromResult<CommitVersionResult.Created?>(null);
    public Action<string>? AfterStore { get; set; }

    public async Task<BlobStoreResult> StoreBlobAsync(string sha256, Stream content, long size, CancellationToken ct)
    {
        var hash = new BlobHash(sha256);
        var reservation = await index.ReserveAsync(hash, size, time.GetUtcNow(), ct);
        if (reservation == BlobReservation.Unavailable)
            return BlobStoreResult.Unavailable;
        if (reservation == BlobReservation.AlreadyPresent)
            return BlobStoreResult.AlreadyPresent;
        store.Objects.Add(hash);
        var confirmed = await index.ConfirmAsync(hash, time.GetUtcNow(), ct, size);
        AfterStore?.Invoke(sha256);
        return confirmed == BlobConfirmation.Confirmed ? BlobStoreResult.Stored : BlobStoreResult.Unavailable;
    }

    public Task<FolderResult> EnsureFolderPathAsync(CurrentPrincipal principal, Guid baseNodeId, string relativePath, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> IsBlobAvailableAsync(string sha256, CancellationToken ct) => throw new NotSupportedException();
    public Task<CommitVersionResult> CommitVersionAsync(CurrentPrincipal principal, CommitVersionRequest request, CancellationToken ct) => throw new NotSupportedException();
    public Task<string?> GetCurrentHashAsync(Guid parentNodeId, string name, CancellationToken ct) => throw new NotSupportedException();
    public Task<TrashResult> TrashAsync(CurrentPrincipal principal, Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<PathLookup>> GetCurrentFilesAsync(Guid baseNodeId, IReadOnlyList<string> relativePaths, CancellationToken ct) => throw new NotSupportedException();
    public Task<bool> IsBlobLinkableAsync(string sha256, Guid userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<TrashFileResult> TrashFileUnderAsync(CurrentPrincipal principal, Guid fileNodeId, Guid ancestorNodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<long> CountActiveFilesUnderAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
    public NameValidationResult ValidateName(string name) => throw new NotSupportedException();
    public Task<InteractiveAuthorizationResult> AuthorizeInteractiveUploadAsync(CurrentPrincipal principal, Guid parentNodeId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<QuotaShortfall>> CheckQuotaAsync(Guid spaceId, Guid userId, long bytes, CancellationToken ct) => throw new NotSupportedException();
    public Task<QuotaReservationResult> ReserveQuotaAsync(QuotaReservationRequest request, CancellationToken ct) => throw new NotSupportedException();
    public Task<QuotaReservationExtendResult> ExtendQuotaReservationAsync(Guid reservationId, DateTimeOffset expiresAt, CancellationToken ct) => throw new NotSupportedException();
    public Task<long> ReleaseQuotaReservationAsync(string holderKind, Guid holderId, string reason, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<QuotaReservationInfo> ListActiveQuotaReservationsAsync(string holderKind, DateTimeOffset createdBefore, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>A generator that answers whatever the test says and gives every call two WebPs of its own.</summary>
internal sealed class ScriptedGenerator : IThumbnailGenerator
{
    private int _calls;

    /// <summary>Runs inside <see cref="GenerateAsync"/>; when it returns null the generator answers Ok.</summary>
    public Func<Stream, CancellationToken, Task<ThumbnailResult?>>? Behavior { get; set; }

    public int Calls => _calls;

    public ImageFormat? Probe(ReadOnlySpan<byte> header) => ImageFormat.Jpeg;

    public async Task<ThumbnailResult> GenerateAsync(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct)
    {
        var call = Interlocked.Increment(ref _calls);
        if (Behavior is not null && await Behavior(source, ct) is { } scripted)
            return scripted;
        return new ThumbnailResult.Ok(
        [
            new GeneratedThumbnail(ThumbnailSize.S, 256, 192, [0x52, 0x49, 0x46, 0x46, (byte)call, 1]),
            new GeneratedThumbnail(ThumbnailSize.M, 1024, 768, [0x52, 0x49, 0x46, 0x46, (byte)call, 2]),
        ]);
    }
}
