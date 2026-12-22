#pragma warning disable CS9113 // skeleton
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Ingest.Application.Interactive;

public sealed record RegisterInteractiveCommand(CurrentPrincipal Principal, Guid? ParentNodeId, IReadOnlyList<InteractiveItemRequest?>? Items);

public sealed record RegisteredInteractiveItem(string ClientKey, string? UploadId, string? ErrorCode);

public abstract record RegisterInteractiveResult
{
    private RegisterInteractiveResult() { }

    public sealed record Registered(Guid BatchId, IReadOnlyList<RegisteredInteractiveItem> Items) : RegisterInteractiveResult;

    /// <summary>The whole request is rejected and nothing is registered. <c>Missing</c> only for <c>quota_exceeded</c>.</summary>
    public sealed record Rejected(string Code, IReadOnlyList<QuotaShortfall>? Missing = null) : RegisterInteractiveResult;
}

public static class InteractiveRequestCodes
{
    public const string InvalidBatch = "invalid_batch";
    public const string BatchTooLarge = "batch_too_large";
    public const string TooManyRegisteredUploads = "too_many_registered_uploads";
    public const string QuotaExceeded = "quota_exceeded";
    public const string UploadNotFound = "upload_not_found";
}

/// <summary>Registers a batch of files a user uploads from the PWA (ingest.md 12.3). The session kind is checked by the inbound adapter.</summary>
public sealed class RegisterInteractiveUploads(
    IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IStorageIngestion storage, IIngestSettings settings, TimeProvider time)
{
    public Task<RegisterInteractiveResult> ExecuteAsync(RegisterInteractiveCommand command, CancellationToken ct) =>
        Task.FromResult<RegisterInteractiveResult>(new RegisterInteractiveResult.Rejected("not_implemented"));
}

/// <summary>Cancels interactive uploads of their owner (ingest.md 12.7). False means "not found": not yours, not interactive or unknown.</summary>
public sealed class CancelInteractiveUploads(IUploadRepository uploads, IIngestUploads ingest, IAuditLog audit, TimeProvider time)
{
    public Task<bool> CancelUploadAsync(CurrentPrincipal principal, string uploadId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(false);

    public Task<bool> CancelBatchAsync(CurrentPrincipal principal, Guid batchId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(false);
}
