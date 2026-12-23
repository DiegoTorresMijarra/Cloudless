using DeviceCloud.Identity.Contracts;
namespace DeviceCloud.Ingest.Application.Tus;

/// <summary>Stable wire codes of the tus endpoint (ingest.md 7.1). The Application layer works with strings so the inbound adapter never names the Domain.</summary>
public static class TusErrorCodes
{
    public const string DeviceSessionRequired = "device_session_required";
    public const string UploadNotFound = "upload_not_found";
    public const string UploadNotReady = "upload_not_ready";
    public const string UploadInProgress = "upload_in_progress";
    public const string UploadGone = "upload_gone";
    public const string UploadFinalizing = "upload_finalizing";
    public const string UploadMetadataMissing = "upload_metadata_missing";
    public const string UploadMetadataMismatch = "upload_metadata_mismatch";
    public const string UploadLengthMismatch = "upload_length_mismatch";
    public const string FileTooLarge = "file_too_large";
    public const string PatchTooLarge = "patch_too_large";
    public const string TooManyOpenUploads = "too_many_open_uploads";
    public const string TooManyUploads = "too_many_uploads";
    public const string DeviceStagingLimit = "device_staging_limit";
    public const string UserStagingLimit = "user_staging_limit";
    public const string StagingFull = "staging_full";
    public const string StorageBusy = "storage_busy";
    public const string UploadNotReceived = "upload_not_received";
    public const string HashMismatch = "hash_mismatch";
    public const string BlobUnavailable = "blob_unavailable";
    public const string NodeActionDenied = "node_action_denied";
    public const string QuotaExceeded = "quota_exceeded";
    public const string NameConflict = "name_conflict";
    public const string NodeInTrash = "node_in_trash";
}

/// <summary>A refused tus request. <see cref="Code"/> is null for the plain tus conflict (offset mismatch) that has no documented code.</summary>
public sealed record TusFailure(string? Code, int Status, string? Field = null, string? ResourceId = null, int? RetryAfterSeconds = null);

public readonly record struct TusOutcome<T>(T? Value, TusFailure? Failure)
{
    public bool IsSuccess => Failure is null;
    public static TusOutcome<T> Ok(T value) => new(value, null);
    public static TusOutcome<T> Fail(TusFailure failure) => new(default, failure);
}

/// <summary>
/// The authenticated uploader: a Device Session (<see cref="DeviceId"/> set, backup uploads) or a Pwa Session
/// (<see cref="DeviceId"/> null, interactive uploads of <see cref="UserId"/>).
/// </summary>
public sealed record TusCaller(Guid? DeviceId, Guid UserId, string? SourceAddress, GlobalRole Role = GlobalRole.User);

public sealed record CreateResourceRequest(TusCaller Caller, IReadOnlyDictionary<string, string> Metadata, long UploadLength);

/// <param name="Completed">The upload is already <c>Received</c> (Size 0): the adapter continues with the finalization (0116).</param>
public sealed record CreatedResource(string TusId, string UploadId, long Size, DateTimeOffset Expires, bool Completed);

public sealed record AppendChunkRequest(TusCaller Caller, string TusId, long ExpectedOffset, Stream Body, long? DeclaredLength);

/// <param name="Completed">The last byte arrived: the upload is <c>Received</c> (finalization is 0116).</param>
public sealed record AppendedChunk(string UploadId, long NewOffset, long Size, DateTimeOffset Expires, bool Completed);

public sealed record ResourceInfo(string UploadId, long Offset, long Size, DateTimeOffset Expires, bool Exists);

/// <summary>Entry point of the tus adapter (use cases CreateUploadResource, AppendChunk, GetResourceOffset, TerminateResource).</summary>
public interface ITusUploads
{
    Task<TusOutcome<CreatedResource>> CreateResourceAsync(CreateResourceRequest request, CancellationToken ct);
    Task<TusOutcome<AppendedChunk>> AppendChunkAsync(AppendChunkRequest request, CancellationToken ct);
    Task<TusOutcome<ResourceInfo>> GetResourceOffsetAsync(TusCaller caller, string tusId, CancellationToken ct);
    Task<TusOutcome<bool>> TerminateResourceAsync(TusCaller caller, string tusId, CancellationToken ct);

    /// <summary>The request did not come from a Device Session: audits <c>ingest.access.denied</c>.</summary>
    Task RecordDeviceSessionDeniedAsync(string principalType, Guid principalId, Guid userId, string operation, string? sourceAddress, CancellationToken ct);

    /// <summary>The free space of the staging volume is below <c>StagingMinFreeBytes</c>.</summary>
    Task<bool> IsStagingFullAsync(CancellationToken ct);
}

/// <summary>In-memory gate of simultaneous PATCH requests per Device (ingest.md 6.3 step 2).</summary>
public interface IUploadConcurrencyGate
{
    /// <summary>Returns a lease to dispose when the PATCH ends, or null when the Device already has <paramref name="max"/> in flight.</summary>
    IDisposable? TryEnter(string key, int max);
}

public sealed class UploadConcurrencyGate : IUploadConcurrencyGate
{
    private readonly Dictionary<string, int> active = [];

    public IDisposable? TryEnter(string key, int max)
    {
        lock (active)
        {
            active.TryGetValue(key, out var n);
            if (n >= max) return null;
            active[key] = n + 1;
        }
        return new Lease(this, key);
    }

    private void Leave(string key)
    {
        lock (active)
        {
            if (!active.TryGetValue(key, out var n)) return;
            if (n <= 1) active.Remove(key); else active[key] = n - 1;
        }
    }

    private sealed class Lease(UploadConcurrencyGate gate, string device) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) gate.Leave(device);
        }
    }
}
