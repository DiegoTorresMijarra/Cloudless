#pragma warning disable CS9113 // red-commit skeleton
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Ingest.Application;

public sealed class IngestUploadsService(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, TimeProvider time) : IIngestUploads
{
    public Task<IReadOnlyList<RegisteredUpload>> RegisterAsync(IReadOnlyList<UploadGrant> grants, bool ready, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RegisteredUpload>>([]);
    public Task<int> ActivateAsync(Guid correlationId, Guid quotaReservationId, CancellationToken ct) => Task.FromResult(0);
    public Task<int> CancelAsync(Guid correlationId, string reason, CancellationToken ct) => Task.FromResult(0);
    public Task<int> CancelUploadsAsync(IReadOnlyCollection<string> uploadIds, string reason, CancellationToken ct) => Task.FromResult(0);
}

public sealed class IngestQueriesService(IUploadRepository uploads) : IIngestQueries
{
    public Task<UploadStatus?> GetAsync(string uploadId, CancellationToken ct) => Task.FromResult<UploadStatus?>(null);
    public Task<IReadOnlyList<UploadStatus>> GetManyAsync(IReadOnlyCollection<string> uploadIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<UploadStatus>>([]);
    public Task<DateTimeOffset?> GetLastActivityAsync(Guid correlationId, CancellationToken ct) => Task.FromResult<DateTimeOffset?>(null);
}
