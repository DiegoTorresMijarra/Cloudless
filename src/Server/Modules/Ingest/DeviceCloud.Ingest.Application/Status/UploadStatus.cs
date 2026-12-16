using DeviceCloud.Audit.Contracts;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application.Status;

/// <param name="Code">Wire code of the failure or cancellation.</param>
/// <param name="Retryable">True when <c>POST /api/uploads/{id}/finalize</c> can still complete the upload (PendingRetry).</param>
public sealed record UploadErrorView(string Code, bool Retryable);

/// <summary>What <c>GET /api/uploads/{uploadId}</c> answers (ingest.md 7.2). <see cref="State"/> is the lowercase snake_case name of the Upload state.</summary>
public sealed record UploadStatusView(string UploadId, string State, long Offset, long Size, string? Result, Guid? VersionId, Guid? NodeId, UploadErrorView? Error);

/// <summary>Use case GetUploadStatus (ingest.md 3.2): the state of an upload of the calling Device, so it can recover after losing a response.</summary>
public interface IGetUploadStatus
{
    Task<TusOutcome<UploadStatusView>> GetAsync(TusCaller caller, string uploadId, CancellationToken ct);
}

/// <summary>Use case RetryFinalize (ingest.md 3.2): runs the finalization again for an upload that is Received or PendingRetry; idempotent.</summary>
public interface IRetryFinalize
{
    Task<TusOutcome<FinalizedUpload>> RetryAsync(TusCaller caller, string uploadId, CancellationToken ct);
}

public sealed class GetUploadStatus(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IAuditLog audit, TimeProvider time) : IGetUploadStatus
{
    public Task<TusOutcome<UploadStatusView>> GetAsync(TusCaller caller, string uploadId, CancellationToken ct)
    {
        _ = (uploads, unitOfWork, audit, time);
        return Task.FromResult(default(TusOutcome<UploadStatusView>));
    }
}

public sealed class RetryFinalize(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadFinalizer finalizer, IAuditLog audit, TimeProvider time) : IRetryFinalize
{
    public Task<TusOutcome<FinalizedUpload>> RetryAsync(TusCaller caller, string uploadId, CancellationToken ct)
    {
        _ = (uploads, unitOfWork, finalizer, audit, time);
        return Task.FromResult(default(TusOutcome<FinalizedUpload>));
    }
}
