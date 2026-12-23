using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Application.Ports;

/// <summary>Size of a thumbnail (storage.md 2.1): <c>S</c> for lists, <c>M</c> for the preview.</summary>
public enum ThumbnailSize { S, M }

/// <summary>State of the generation of the thumbnails of a Blob (storage.md 2.1 and 6.10).</summary>
public enum ThumbnailStatus { Pending, Processing, Ready, Failed, Unsupported }

/// <summary>Image formats the generator reads. HEIC goes through a different decoder and can be switched off (<c>Thumbnails.HeicEnabled</c>).</summary>
public enum ImageFormat { Jpeg, Png, WebP, Heic }

/// <summary>Row of <c>ThumbnailTask</c>. <see cref="LeasedUntil"/> is also the lease token: only the holder of the value it got from the claim can finish the task.</summary>
public sealed record ThumbnailTask(
    BlobHash Source, ThumbnailStatus Status, int Attempts, DateTimeOffset? NextAttemptAt, DateTimeOffset? LeasedUntil, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Row of <c>Thumbnail</c>: the WebP of one size, stored as a Blob of its own (<see cref="ThumbBlob"/>).</summary>
public sealed record Thumbnail(BlobHash Source, ThumbnailSize Size, BlobHash ThumbBlob, int Width, int Height, DateTimeOffset CreatedAt);

/// <summary>What the generator must produce: the longest side of each size and the pixel limit of the source (never enlarged).</summary>
public sealed record ThumbnailSpec(int SmallSide, int MediumSide, long MaxSourcePixels, int Quality = 80)
{
    public static ThumbnailSpec Default(long maxSourcePixels) => new(256, 1024, maxSourcePixels);
}

/// <summary>A WebP image of one size, in memory (it is at most a few hundred KiB).</summary>
public sealed record GeneratedThumbnail(ThumbnailSize Size, int Width, int Height, byte[] WebP);

/// <summary>Result of the generator. <see cref="Failed.Permanent"/> failures (a limit exceeded) are never retried.</summary>
public abstract record ThumbnailResult
{
    public sealed record Ok(IReadOnlyList<GeneratedThumbnail> Thumbnails) : ThumbnailResult;

    public sealed record Unsupported : ThumbnailResult;

    public sealed record Failed(string Reason, bool Permanent) : ThumbnailResult;
}

/// <summary>
/// Port: decodes an image and produces its thumbnails (storage.md 3.1). One decode yields the two sizes (spike S6). Adapters never throw for a
/// bad image: they answer <see cref="ThumbnailResult.Failed"/>.
/// </summary>
public interface IThumbnailGenerator
{
    /// <summary>The format of the image by its first bytes, or null if it cannot be thumbnailed (not an image, or HEIC while it is switched off).</summary>
    ImageFormat? Probe(ReadOnlySpan<byte> header);

    /// <summary><paramref name="source"/> must be seekable. Cancelling the token (the timeout of the settings) ends the work.</summary>
    Task<ThumbnailResult> GenerateAsync(Stream source, ImageFormat format, ThumbnailSpec spec, CancellationToken ct);
}

/// <summary>Persistence of thumbnails and their task queue (storage.md 3.1, 6.10 and 6.14 N7).</summary>
public interface IThumbnailRepository
{
    /// <summary>Queues the Blob if it is <c>Present</c> and has no task yet. Idempotent. True when a task was created.</summary>
    Task<bool> EnqueueAsync(BlobHash source, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// One short statement (no transaction held afterwards): takes the next due task (<c>Pending</c> with <c>NextAttemptAt</c> reached, or <c>Processing</c>
    /// with an expired lease) with <c>FOR UPDATE SKIP LOCKED</c>, sets <c>Processing</c>, <c>LeasedUntil = now + lease</c>, <c>Attempts + 1</c>. Null if there is none.
    /// </summary>
    Task<ThumbnailTask?> ClaimNextAsync(DateTimeOffset now, TimeSpan lease, CancellationToken ct);

    /// <summary>
    /// Inside the unit of work, with the Blobs already locked (section 6.4): if the lease is still the holder's, replaces the thumbnails of the source and
    /// leaves the task <c>Ready</c>. False (nothing written) if the lease was lost.
    /// </summary>
    Task<bool> CompleteAsync(BlobHash source, DateTimeOffset lease, IReadOnlyList<Thumbnail> thumbnails, DateTimeOffset now, CancellationToken ct);

    /// <summary>Ends the attempt without thumbnails: <c>Pending</c> (retry at <paramref name="nextAttemptAt"/>), <c>Failed</c> or <c>Unsupported</c>. False if the lease was lost.</summary>
    /// <param name="refundAttempt">The attempt does not count (the process is shutting down): <c>Attempts - 1</c>.</param>
    Task<bool> ReleaseAsync(BlobHash source, DateTimeOffset lease, ThumbnailStatus status, DateTimeOffset? nextAttemptAt, string? error, DateTimeOffset now, CancellationToken ct, bool refundAttempt = false);

    /// <summary>Removes the task of the holder of the lease: its source is gone or is going (not <c>Present</c>), so there is nothing to do. False if the lease was lost.</summary>
    Task<bool> DiscardAsync(BlobHash source, DateTimeOffset lease, CancellationToken ct);

    Task<ThumbnailTask?> GetTaskAsync(BlobHash source, CancellationToken ct);

    Task<Thumbnail?> GetAsync(BlobHash source, ThumbnailSize size, CancellationToken ct);

    /// <summary>How many tasks are waiting (<c>Pending</c> or <c>Processing</c>) and how many ended <c>Failed</c>.</summary>
    Task<ThumbnailBacklog> CountBacklogAsync(CancellationToken ct);
}

public sealed record ThumbnailBacklog(int Pending, int Failed);
