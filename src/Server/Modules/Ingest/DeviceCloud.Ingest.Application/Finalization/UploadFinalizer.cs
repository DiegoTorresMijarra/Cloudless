using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Application.Tus;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Ingest.Application.Finalization;

/// <summary>What a finalized upload produced. <see cref="Result"/> is <c>created</c>, <c>unchanged</c> or <c>superseded</c>.</summary>
public sealed record FinalizedUpload(string Result, Guid? VersionId, Guid? NodeId);

/// <summary>Finalization of a received upload (ingest.md 6.4): hash, Blob, Version. Every step is idempotent and none keeps a transaction open.</summary>
public interface IUploadFinalizer
{
    Task<TusOutcome<FinalizedUpload>> FinalizeAsync(string uploadId, TusCaller caller, CancellationToken ct);
}

/// <summary>Remembers when Ingest last extended the quota reservation of each Ejecución, to apply the single rule of backup.md 6.12.</summary>
public sealed class ReservationExtensionTracker
{
}

public sealed class UploadFinalizer(
    IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, IIngestSettings settings,
    IStorageIngestion storage, IIdentityQueries identity, IIngestEventPublisher events, IAuditLog audit,
    ReservationExtensionTracker extensions, TimeProvider time) : IUploadFinalizer
{
    private readonly object[] skeleton = [uploads, unitOfWork, staging, settings, storage, identity, events, audit, extensions, time];

    public Task<TusOutcome<FinalizedUpload>> FinalizeAsync(string uploadId, TusCaller caller, CancellationToken ct) =>
        Task.FromResult(TusOutcome<FinalizedUpload>.Ok(new FinalizedUpload("", null, null)));
}
