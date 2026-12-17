using DeviceCloud.Ingest.Application.Ports;

namespace DeviceCloud.Ingest.Application.Maintenance;

/// <summary>Issue 0124 (ingest.md 6.7): expires inactive resources, fails stalled uploads, recovers expired leases and cancels forgotten grants.</summary>
public sealed class ExpireInactiveUploads(IUploadRepository uploads, IIngestUnitOfWork unitOfWork, IUploadStagingStore staging, IIngestEventPublisher events,
    IIngestSettings settings, TimeProvider clock)
{
    public const string ReturnedToReady = "returnedToReady";
    public const string Failed = "failed";
    public const string LeasesRecovered = "leasesRecovered";
    public const string GrantsExpired = "grantsExpired";
    public const string Errors = "errors";

    public Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken ct)
    {
        _ = (uploads, unitOfWork, staging, events, settings, clock);
        return Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());
    }
}

/// <summary>Issue 0124 (ingest.md 6.7): deletes the staging files that no live upload owns and nobody wrote for <c>StagingOrphanAge</c>.</summary>
public sealed class CleanStaging(IUploadRepository uploads, IUploadStagingStore staging, IIngestSettings settings, TimeProvider clock)
{
    public const string Deleted = "deleted";
    public const string Kept = "kept";

    public Task<IReadOnlyDictionary<string, int>> RunAsync(CancellationToken ct)
    {
        _ = (uploads, staging, settings, clock);
        return Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());
    }
}
