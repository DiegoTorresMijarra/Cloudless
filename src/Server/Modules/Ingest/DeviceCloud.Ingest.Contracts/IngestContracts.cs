namespace DeviceCloud.Ingest.Contracts;

/// <summary>What Backup authorizes and Ingest stores for one file (ingest.md section 3.2).</summary>
public sealed record UploadGrant(
    string GrantKey,
    Guid CorrelationId,
    Guid DeviceId, Guid UserId,
    Guid BaseNodeId,
    string RelativeDirectory,
    string FileName,
    string NodePath,
    string Sha256, long Size, DateTimeOffset SourceMTime,
    Guid? QuotaReservationId, long ReservedShareBytes);

/// <summary>The upload a grant resolved to. Registering the same (CorrelationId, GrantKey) again returns the same <see cref="UploadId"/>.</summary>
public sealed record RegisteredUpload(string GrantKey, string UploadId);

/// <summary>State of an upload as Backup sees it (reconciliation and replan). <see cref="State"/> is the name of the Ingest state.</summary>
public sealed record UploadStatus(
    string UploadId, Guid CorrelationId, string GrantKey, string State, long Offset, long Size,
    string? Result, Guid? VersionId, Guid? NodeId, string? FailureCode, string? CancelReason, bool CancelRequested);

/// <summary>Registers, activates and cancels the uploads a plan authorizes. Each call is one short transaction (ingest.md 6.6).</summary>
public interface IIngestUploads
{
    /// <summary>Idempotent by (CorrelationId, GrantKey). A zero-byte grant may be ready without a reservation.</summary>
    Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct);
    /// <summary>Waiting to Ready and sets the reservation on every upload of the correlation, in one transaction; idempotent. Returns how many it moved.</summary>
    Task<int> ActivateAsync(Guid correlationId, Guid? quotaReservationId, CancellationToken ct);
    /// <summary>Cancels every non-terminal upload of the correlation. Returns how many it cancelled or marked for cancellation.</summary>
    Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct);
    Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct);
}

public interface IIngestQueries
{
    Task<UploadStatus?> GetAsync(string uploadId, CancellationToken ct);
    Task<IReadOnlyList<UploadStatus>> GetManyAsync(IReadOnlyCollection<string> uploadIds, CancellationToken ct);
    Task<DateTimeOffset?> GetLastActivityAsync(Guid correlationId, CancellationToken ct);
}

/// <summary>An event of the Ingest module (ingest.md 7.3). Published in process after the commit, with no outbox.</summary>
public interface IIngestEvent;

public interface IIngestEventHandler<in TEvent> where TEvent : IIngestEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>What registered the upload (ingest.md 12): a handler of backup results ignores the interactive ones.</summary>
public enum IngestUploadKind { Backup, Interactive }

public sealed record UploadCommitted(
    string UploadId, Guid CorrelationId, string GrantKey, string Result, Guid? VersionId, Guid NodeId, long Size,
    IngestUploadKind Kind = IngestUploadKind.Backup) : IIngestEvent;

public sealed record UploadFailed(string UploadId, Guid CorrelationId, string GrantKey, string Code, IngestUploadKind Kind = IngestUploadKind.Backup) : IIngestEvent;

/// <summary>Audit actions of the module (ingest.md 7.4). Never content nor local paths of the Device.</summary>
public static class IngestAuditActions
{
    public const string HashMismatch = "ingest.upload.hash_mismatch";
    public const string MetadataMismatch = "ingest.upload.metadata_mismatch";
    public const string Failed = "ingest.upload.failed";
    public const string AccessDenied = "ingest.access.denied";
}
