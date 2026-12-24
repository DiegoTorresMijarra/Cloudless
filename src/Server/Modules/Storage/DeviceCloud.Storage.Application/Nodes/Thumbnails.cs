using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>Queues the Blob of every new Version for thumbnails (issue 0066). Idempotent; a lost event is repaired by <see cref="NodeThumbnails"/> when someone asks.</summary>
public sealed class FileVersionCreatedThumbnailHandler(IThumbnailRepository thumbnails, TimeProvider time) : IStorageEventHandler<FileVersionCreated>
{
    public async Task HandleAsync(FileVersionCreated @event, CancellationToken ct)
    {
        if (BlobHash.TryParse(@event.BlobHash, out var hash))
            await thumbnails.EnqueueAsync(hash, time.GetUtcNow(), ct);
    }
}

/// <summary>
/// The decodes that outlived their timeout (issue 0066). A decoder cannot be interrupted, so the worker walks away from it; the temporary file it reads must
/// stay until it ends, and nobody claims another task meanwhile (a second image in memory next to the first one is what the limit wants to avoid). Singleton.
/// </summary>
public sealed class AbandonedDecodes
{
    private int _count;

    /// <summary>How many abandoned decodes are still running.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Keeps <paramref name="resource"/> alive until <paramref name="decode"/> ends, and counts it meanwhile.</summary>
    public void Track(Task decode, IAsyncDisposable resource)
    {
        Interlocked.Increment(ref _count);
        _ = decode.ContinueWith(async _ =>
        {
            try
            {
                await resource.DisposeAsync();
            }
            finally
            {
                Interlocked.Decrement(ref _count);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
    }
}

/// <summary>What one pass of <see cref="ProcessThumbnails"/> did.</summary>
public enum ThumbnailRunOutcome { Idle, Ready, Unsupported, Failed, Retry, Discarded }

/// <summary>
/// Generates the thumbnails of the queued Blobs (issue 0066, storage.md 6.10 and 6.14 N7). The task is claimed with a short lease and no transaction stays
/// open while the image is read, decoded and stored; the result is registered in a second short transaction that locks the Blobs in hash order (6.4).
/// A worker that dies leaves an expired lease that the next claim takes over.
/// </summary>
public sealed class ProcessThumbnails(
    IThumbnailRepository thumbnails,
    IBlobIndex blobs,
    IBlobStore blobStore,
    IStorageIngestion ingestion,
    IThumbnailGenerator generator,
    IStorageUnitOfWork unitOfWork,
    IStorageSettings settings,
    TimeProvider time,
    AbandonedDecodes abandoned)
{
    /// <summary>Margin added to the timeout so that a lease never expires while the work is still allowed to run.</summary>
    private static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(60);

    /// <summary>Wait before the first retry; it grows by this factor with every attempt.</summary>
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(30);

    private const int BackoffFactor = 4;
    private const int HeaderBytes = 32;

    public static TimeSpan Backoff(int attempts) => FirstBackoff * Math.Pow(BackoffFactor, Math.Max(attempts - 1, 0));

    /// <summary>Takes one due task and works on it. <see cref="ThumbnailRunOutcome.Idle"/> when there is nothing to do.</summary>
    public async Task<ThumbnailRunOutcome> RunOnceAsync(CancellationToken ct)
    {
        // An abandoned decode (a timeout) is still using memory: no new image until it ends.
        if (abandoned.Count > 0)
            return ThumbnailRunOutcome.Idle;
        var s = settings.Current.Thumbnails;
        var lease = TimeSpan.FromSeconds(s.TimeoutSeconds) + LeaseMargin;
        var task = await thumbnails.ClaimNextAsync(time.GetUtcNow(), lease, ct);
        if (task is null)
            return ThumbnailRunOutcome.Idle;
        var token = task.LeasedUntil ?? throw new InvalidOperationException("A claimed task has a lease.");

        // A task that keeps killing its worker comes back with an expired lease and a higher count: stop before trying again.
        if (task.Attempts > s.MaxAttempts)
            return await FinishAsync(task, token, ThumbnailStatus.Failed, null, "attempts_exhausted", ct);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(s.TimeoutSeconds));
            return await WorkAsync(task, token, s, timeout.Token, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The process is stopping: the attempt was not the image's fault. The task goes back without spending it, so the next process starts clean.
            await ReleaseOnShutdownAsync(task, token);
            throw;
        }
        catch (OperationCanceledException)
        {
            return await FailAttemptAsync(task, token, "timeout", permanent: false, s, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return await FailAttemptAsync(task, token, $"error: {e.GetType().Name}", permanent: false, s, ct);
        }
    }

    private async Task ReleaseOnShutdownAsync(ThumbnailTask task, DateTimeOffset token)
    {
        try
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await thumbnails.ReleaseAsync(task.Source, token, ThumbnailStatus.Pending, null, null, time.GetUtcNow(), grace.Token, refundAttempt: true);
        }
        catch (Exception)
        {
            // Best effort: if it fails the lease expires and the task is taken again.
        }
    }

    private async Task<ThumbnailRunOutcome> WorkAsync(ThumbnailTask task, DateTimeOffset token, ThumbnailSettings s, CancellationToken work, CancellationToken stop)
    {
        var record = await blobs.GetAsync(task.Source, work);
        if (record is null || record.State != BlobState.Present)
        {
            // The source is gone or going: nothing to do and nothing to report. (The sweep removes the task too; this covers the one that was already claimed.)
            await thumbnails.DiscardAsync(task.Source, token, stop);
            return ThumbnailRunOutcome.Discarded;
        }
        if (record.Size > s.MaxSourceBytes)
            return await FinishAsync(task, token, ThumbnailStatus.Failed, null, "source_too_large", stop);

        string temp = Path.Combine(Path.GetTempPath(), $"dc-thumb-{Guid.NewGuid():N}");
        try
        {
            ImageFormat? format;
            await using (var source = await OpenAsync(task.Source, work))
            {
                var header = new byte[HeaderBytes];
                var read = await source.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, work);
                format = generator.Probe(header.AsSpan(0, read));
                if (format is null)
                    return await FinishAsync(task, token, ThumbnailStatus.Unsupported, null, null, stop);
            }

            // The decoders need a seekable input, and the object may live in S3: copy it to a temporary file, bounded by the limit.
            // The file is not disposed here: if the decode outlives the timeout it keeps reading it (see AbandonedDecodes).
            FileStream? file = new(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            Task<ThumbnailResult>? decode = null;
            try
            {
                await using (var source = await OpenAsync(task.Source, work))
                    await CopyBoundedAsync(source, file, s.MaxSourceBytes, work);
                file.Position = 0;
                decode = generator.GenerateAsync(file, format.Value, ThumbnailSpec.Default(s.MaxSourcePixels), work);
                // The generator may not be interruptible (a native decoder): stop waiting for it when the token of the timeout fires.
                var result = await decode.WaitAsync(work);
                await file.DisposeAsync();
                file = null;
                switch (result)
                {
                    case ThumbnailResult.Ok ok:
                        return await StoreAndRegisterAsync(task, token, ok.Thumbnails, s, work, stop);
                    case ThumbnailResult.Unsupported:
                        return await FinishAsync(task, token, ThumbnailStatus.Unsupported, null, null, stop);
                    case ThumbnailResult.Failed failed:
                        return await FailAttemptAsync(task, token, failed.Reason, failed.Permanent, s, stop);
                    default:
                        throw new InvalidOperationException("Unknown thumbnail result.");
                }
            }
            catch (OperationCanceledException) when (decode is { IsCompleted: false } && file is not null)
            {
                // The decode is still running: it keeps the file and the memory until it ends; meanwhile nobody claims another task.
                abandoned.Track(decode, file);
                file = null;
                throw;
            }
            finally
            {
                if (file is not null)
                    await file.DisposeAsync();
            }
        }
        catch (BlobNotFoundException)
        {
            return await FailAttemptAsync(task, token, "source_missing_in_engine", permanent: false, s, stop);
        }
    }

    private Task<Stream> OpenAsync(BlobHash hash, CancellationToken ct) => blobStore.OpenReadAsync(hash, null, ct);

    private static async Task CopyBoundedAsync(Stream source, Stream target, long limit, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += n;
            if (total > limit)
                throw new InvalidDataException("The source is larger than the limit.");
            await target.WriteAsync(buffer.AsMemory(0, n), ct);
        }
    }

    private async Task<ThumbnailRunOutcome> StoreAndRegisterAsync(ThumbnailTask task, DateTimeOffset token, IReadOnlyList<GeneratedThumbnail> generated, ThumbnailSettings s, CancellationToken work, CancellationToken stop)
    {
        var rows = new List<Ports.Thumbnail>();
        foreach (var g in generated)
        {
            var hash = BlobHash.FromBytes(System.Security.Cryptography.SHA256.HashData(g.WebP));
            using var content = new MemoryStream(g.WebP, writable: false);
            var stored = await ingestion.StoreBlobAsync(hash.Value, content, g.WebP.Length, work);
            if (stored is not (BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent))
                return await FailAttemptAsync(task, token, $"store_{stored}", permanent: false, s, stop);
            rows.Add(new Ports.Thumbnail(task.Source, g.Size, hash, g.Width, g.Height, time.GetUtcNow()));
        }

        // The generation is over: from here on a cancellation of the timeout must not leave the registration half done.
        var outcome = await unitOfWork.ExecuteAsync<ThumbnailRunOutcome>(async token2 =>
        {
            var hashes = rows.Select(r => r.ThumbBlob).Append(task.Source).Distinct().ToList();
            var locked = (await blobs.LockManyAsync(hashes, token2)).ToDictionary(r => r.Hash);
            // The origin went away while the thumbnails were made: nothing is registered, the WebPs stay unreferenced for the garbage collector.
            if (!locked.TryGetValue(task.Source, out var origin) || origin.State != BlobState.Present)
                return ThumbnailRunOutcome.Discarded;
            if (rows.Any(r => !locked.TryGetValue(r.ThumbBlob, out var w) || w.State != BlobState.Present))
                return ThumbnailRunOutcome.Retry;
            if (!await thumbnails.CompleteAsync(task.Source, token, rows, time.GetUtcNow(), token2))
                return ThumbnailRunOutcome.Discarded;
            foreach (var r in rows)
                await blobs.AddReferenceAsync(r.ThumbBlob, token2);
            return ThumbnailRunOutcome.Ready;
        }, stop);

        return outcome == ThumbnailRunOutcome.Retry
            ? await FailAttemptAsync(task, token, "thumbnail_blob_unavailable", permanent: false, s, stop)
            : outcome;
    }

    private async Task<ThumbnailRunOutcome> FailAttemptAsync(ThumbnailTask task, DateTimeOffset token, string reason, bool permanent, ThumbnailSettings s, CancellationToken ct)
    {
        if (permanent || task.Attempts >= s.MaxAttempts)
            return await FinishAsync(task, token, ThumbnailStatus.Failed, null, reason, ct);
        return await FinishAsync(task, token, ThumbnailStatus.Pending, time.GetUtcNow() + Backoff(task.Attempts), reason, ct);
    }

    private async Task<ThumbnailRunOutcome> FinishAsync(ThumbnailTask task, DateTimeOffset token, ThumbnailStatus status, DateTimeOffset? next, string? error, CancellationToken ct)
    {
        var done = await thumbnails.ReleaseAsync(task.Source, token, status, next, error, time.GetUtcNow(), ct);
        if (!done)
            return ThumbnailRunOutcome.Discarded;
        return status switch
        {
            ThumbnailStatus.Unsupported => ThumbnailRunOutcome.Unsupported,
            ThumbnailStatus.Pending => ThumbnailRunOutcome.Retry,
            _ => ThumbnailRunOutcome.Failed,
        };
    }
}

/// <summary>An open thumbnail. The caller must dispose it.</summary>
public sealed class ThumbnailDownload(Stream content, string hash, long length, int width, int height, bool notModified = false) : IAsyncDisposable
{
    /// <summary>The caller already has this WebP (its <c>If-None-Match</c> matched): the object was not opened and <see cref="Content"/> is empty.</summary>
    public bool NotModified { get; } = notModified;

    public Stream Content { get; } = content;

    /// <summary>SHA-256 of the WebP Blob: the <c>ETag</c>.</summary>
    public string Hash { get; } = hash;

    public long Length { get; } = length;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>Read a thumbnail of a Version (issue 0066, storage.md 6.10 and 9.2). Same permissions as the content: <c>read</c> for the current Version, <c>history</c> for a previous one.</summary>
public sealed class NodeThumbnails(
    INodeRepository nodes,
    IFileVersionRepository versions,
    IThumbnailRepository thumbnails,
    IBlobStore blobStore,
    NodeAccessGuard guard,
    IAuditLog audit,
    TimeProvider time)
{
    public async Task<ThumbnailDownload> GetAsync(CurrentPrincipal principal, Guid nodeId, ThumbnailSize size, Guid? versionId, string? sourceAddress, CancellationToken ct, Func<string, bool>? alreadyHas = null)
    {
        await guard.RefuseDeviceAsync(principal, sourceAddress, ct);
        var node = await nodes.GetAsync(new NodeId(nodeId), ct) ?? throw new NodeException(NodeErrorCodes.NodeNotFound);
        var version = versionId is { } id ? await versions.GetAsync(new FileVersionId(id), ct) : null;
        var previous = version is { IsCurrent: false } && version.NodeId == node.Id;
        var access = await guard.RequireAsync(principal, previous ? NodeActions.History : NodeActions.Read, nodeId, sourceAddress, ct);
        if (!access.IsAllowed)
            throw new NodeException(access.ErrorCode!);
        if (node.Kind != NodeKind.File)
            throw new NodeException(NodeErrorCodes.NotAFile, "Only a file has thumbnails.");
        if (versionId is null)
            version = await versions.GetCurrentAsync(node.Id, ct);
        if (version is null || version.NodeId != node.Id)
            throw new NodeException(NodeErrorCodes.VersionNotFound);

        var thumbnail = await thumbnails.GetAsync(version.BlobHash, size, ct);
        if (thumbnail is null)
        {
            var task = await thumbnails.GetTaskAsync(version.BlobHash, ct);
            if (task is null)
            {
                // The event of the new Version was lost (there is no outbox, Q36): queue it now, it is idempotent.
                var queued = await thumbnails.EnqueueAsync(version.BlobHash, time.GetUtcNow(), ct);
                // Not queued and still no task: the Blob is not Present (it is being deleted or is not confirmed), so there will be no thumbnail: do not say "pending" forever.
                if (!queued && await thumbnails.GetTaskAsync(version.BlobHash, ct) is null)
                    throw Unavailable("unavailable");
                throw Unavailable("pending");
            }
            throw Unavailable(task.Status switch
            {
                ThumbnailStatus.Failed => "failed",
                ThumbnailStatus.Unsupported => "unsupported",
                _ => "pending",
            });
        }

        // The ETag is the hash of the WebP: when the caller has it, the engine is not touched.
        if (alreadyHas?.Invoke(thumbnail.ThumbBlob.Value) == true)
            return new ThumbnailDownload(Stream.Null, thumbnail.ThumbBlob.Value, 0, thumbnail.Width, thumbnail.Height, notModified: true);

        try
        {
            var content = await blobStore.OpenReadAsync(thumbnail.ThumbBlob, null, ct);
            return new ThumbnailDownload(content, thumbnail.ThumbBlob.Value, content.CanSeek ? content.Length : 0, thumbnail.Width, thumbnail.Height);
        }
        catch (BlobNotFoundException e)
        {
            await audit.RecordAsync(new AuditRecord(time.GetUtcNow(), NodeAccessGuard.ToAuditPrincipal(principal), StorageAuditActions.GcBlobMissing, AuditOutcome.Failed,
                nodeId, null, new Dictionary<string, string> { ["hash"] = thumbnail.ThumbBlob.Value, ["versionId"] = version.Id.Value.ToString() }, sourceAddress), CancellationToken.None);
            throw new BlobMissingException(thumbnail.ThumbBlob.Value, version.Id.Value, e);
        }
    }

    private static NodeException Unavailable(string status) =>
        new(NodeErrorCodes.ThumbnailNotAvailable, "There is no thumbnail for this Version.")
        {
            Extensions = new Dictionary<string, object?> { ["status"] = status },
        };
}
