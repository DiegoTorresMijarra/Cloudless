using DeviceCloud.Audit.Contracts;
using DeviceCloud.Ingest.Application.Finalization;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Ingest.Domain;

namespace DeviceCloud.Ingest.Application.Status;

/// <param name="Code">Wire code of the failure or cancellation.</param>
/// <param name="Retryable">True when <c>POST /api/uploads/{id}/finalize</c> can still complete the upload (PendingRetry).</param>
public sealed record UploadErrorView(string Code, bool Retryable);

/// <summary>What <c>GET /api/uploads/{uploadId}</c> answers (ingest.md 7.2). <see cref="State"/> is the lowercase snake_case name of the Upload state.</summary>
public sealed record UploadStatusView(string UploadId, string State, long Offset, long Size, string? Result, Guid? VersionId, Guid? NodeId, UploadErrorView? Error,
    string? FinalName = null, bool? IsCurrent = null);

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
    public async Task<TusOutcome<UploadStatusView>> GetAsync(TusCaller caller, string uploadId, CancellationToken ct)
    {
        var (view, record) = await unitOfWork.ExecuteAsync<(UploadStatusView?, AuditRecord?)>(async token =>
        {
            var upload = await uploads.GetAsync(new UploadId(uploadId), token);
            if (upload is null) return (null, null);
            if (UploadAccess.Check(upload, caller) == OwnerCheck.NotFound) return (null, UploadAccess.Denied(time, caller, upload.Id.Value));
            return (ViewOf(upload), null);
        }, ct);
        if (record is not null) await audit.RecordAsync(record, ct);
        return view is null
            ? TusOutcome<UploadStatusView>.Fail(new TusFailure(TusErrorCodes.UploadNotFound, 404))
            : TusOutcome<UploadStatusView>.Ok(view);
    }

    private static UploadStatusView ViewOf(Upload u)
    {
        var offset = u.State is UploadState.Waiting or UploadState.Ready ? 0 : u.State == UploadState.Receiving ? u.Offset : u.Size;
        var committed = u.State == UploadState.Committed;
        return new UploadStatusView(u.Id.Value, StateName(u.State), offset, u.Size,
            committed ? UploadWire.Result(u.Result ?? UploadResult.Created) : null,
            committed ? u.VersionId : null,
            // An interactive upload that added no Version keeps the folder as NodeId, like a backup one: it is not the Node of the File.
            committed && (u.Kind == UploadKind.Backup || u.VersionId is not null) ? u.NodeId?.Value : null, ErrorOf(u),
            committed ? u.FinalName : null, committed ? u.IsCurrent : null);
    }

    private static UploadErrorView? ErrorOf(Upload u) => u.State switch
    {
        UploadState.PendingRetry => new UploadErrorView(u.FailureCode ?? UploadFailureCodes.BlobUnavailable, true),
        UploadState.Failed => new UploadErrorView(u.FailureCode ?? "", false),
        UploadState.HashMismatch => new UploadErrorView(UploadFailureCodes.HashMismatch, false),
        UploadState.Cancelled => new UploadErrorView(u.CancelReason ?? TusErrorCodes.UploadGone, false),
        _ => null,
    };

    private static string StateName(UploadState state) => state switch
    {
        UploadState.Waiting => "waiting",
        UploadState.Ready => "ready",
        UploadState.Receiving => "receiving",
        UploadState.Received => "received",
        UploadState.Finalizing => "finalizing",
        UploadState.PendingRetry => "pending_retry",
        UploadState.Committed => "committed",
        UploadState.HashMismatch => "hash_mismatch",
        UploadState.Failed => "failed",
        _ => "cancelled",
    };
}

public sealed class RetryFinalize(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadFinalizer finalizer, IUploadStagingStore staging, IAuditLog audit, TimeProvider time) : IRetryFinalize
{
    public async Task<TusOutcome<FinalizedUpload>> RetryAsync(TusCaller caller, string uploadId, CancellationToken ct)
    {
        // Ownership first, so a refusal is audited; the finalizer owns every state rule (Received/PendingRetry run, Committed answers its result, the rest refuse).
        var (known, record, receiving) = await unitOfWork.ExecuteAsync<(bool, AuditRecord?, (string Key, long Size)?)>(async token =>
        {
            var upload = await uploads.GetAsync(new UploadId(uploadId), token);
            if (upload is null) return (false, null, null);
            if (UploadAccess.Check(upload, caller) == OwnerCheck.NotFound) return (false, UploadAccess.Denied(time, caller, upload.Id.Value), null);
            return (true, null, upload.State == UploadState.Receiving && upload.StagingKey is { } key ? (key.Value, upload.Size) : null);
        }, ct);
        if (record is not null) await audit.RecordAsync(record, ct);
        if (!known) return TusOutcome<FinalizedUpload>.Fail(new TusFailure(TusErrorCodes.UploadNotFound, 404));
        if (receiving is { } stuck) await RegisterCompleteStagingAsync(new UploadId(uploadId), stuck.Key, stuck.Size, ct);
        return await finalizer.FinalizeAsync(uploadId, caller, ct);
    }

    /// <summary>A Receiving upload whose staging already holds the whole file lost its last registration (a database error or a crash after the write): register it so it can finalize.</summary>
    private async Task RegisterCompleteStagingAsync(UploadId id, string key, long size, CancellationToken ct)
    {
        long length;
        try { length = await staging.GetLengthAsync(key, ct); }
        catch (StagingNotFoundException) { return; }
        if (size == 0 || length != size) return;
        await unitOfWork.ExecuteAsync(async token =>
        {
            var upload = await uploads.LockAsync(id, token);
            if (upload is null || upload.State != UploadState.Receiving || length < upload.Offset) return false;
            upload.RecordProgress(length, time.GetUtcNow());
            await uploads.UpdateAsync(upload, token);
            return true;
        }, ct);
    }
}

internal static class UploadAccess
{
    /// <summary>A Device Session owns the backup uploads of its Device; a Pwa Session the interactive uploads of its user (ingest.md 12.4).</summary>
    public static OwnerCheck Check(Upload upload, TusCaller caller) =>
        caller.DeviceId is { } device ? upload.CheckOwner(new DeviceId(device)) : upload.CheckInteractiveOwner(new UserId(caller.UserId));

    public static AuditPrincipal Principal(TusCaller caller) =>
        caller.DeviceId is { } device ? AuditPrincipal.Device(device, caller.UserId) : AuditPrincipal.User(caller.UserId);

    public static AuditRecord Denied(TimeProvider time, TusCaller caller, string uploadId) =>
        new(time.GetUtcNow(), Principal(caller), IngestAuditActions.AccessDenied, AuditOutcome.Denied, null, null,
            new Dictionary<string, string> { ["reason"] = "upload_not_owned", ["uploadId"] = uploadId }, caller.SourceAddress);
}

internal static class UploadWire
{
    public static string Result(UploadResult result) => result switch
    {
        UploadResult.Unchanged => "unchanged",
        UploadResult.Superseded => "superseded",
        _ => "created",
    };
}
