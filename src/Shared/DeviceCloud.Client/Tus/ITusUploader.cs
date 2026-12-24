namespace DeviceCloud.Client.Tus;

/// <summary>Uploads the content of one upload over tus and waits for the server to confirm it (cliente-dotnet.md 5).</summary>
public interface ITusUploader
{
    Task<TusUploadOutcome> UploadAsync(TusUploadRequest request, IUploadSource source, IBandwidthLimiter limiter,
        IProgress<long>? progress, CancellationToken ct);
}

/// <summary>The content of a file, opened from a position; the stream is read up to the size of the upload and then disposed.</summary>
public interface IUploadSource
{
    Task<Stream> OpenAsync(long offset, CancellationToken ct);
}

/// <summary>Shared by every upload: waits until <paramref name="bytes"/> more bytes of content may be sent (agente-pc.md 6).</summary>
public interface IBandwidthLimiter
{
    ValueTask WaitAsync(int bytes, CancellationToken ct);
}

/// <param name="Sha256"><c>sha256:&lt;hex&gt;</c>, as the plan grants it.</param>
/// <param name="Location">The resource of an earlier attempt, as <see cref="LocationCreated"/> reported it.</param>
/// <param name="LocationCreated">Called before any content is sent to a resource, so that the caller can persist it.</param>
public sealed record TusUploadRequest(
    string UploadId, Guid RunId, string NodePath, string Sha256, long Size, DateTimeOffset Mtime,
    long MaxPatchBytes, long ChunkMaxBytes, Uri? Location = null, Func<Uri, CancellationToken, Task>? LocationCreated = null,
    CancellationToken Stop = default);

public enum TusUploadResult
{
    Created,
    Unchanged,
    Superseded,
    HashMismatch,
    Gone,
}

/// <param name="VersionId">Only known when the result was read from the status of the upload.</param>
public sealed record TusUploadOutcome(TusUploadResult Result, Guid? VersionId = null);
