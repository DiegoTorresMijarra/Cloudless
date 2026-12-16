using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0112: classifies a batch of the manifest, idempotently by <c>batchId</c> (protocolo-backup.md 4.5, backup.md 6.4).</summary>
public sealed class SubmitManifestBatch(JobSupport support, IBackupRunRepository runs, IBackupJobRepository jobs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork,
    IStorageIngestion ingestion, IStorageQueries queries, IIngestUploads uploads, IBackupLimits limits)
{
    public Task<JobOutcome<ManifestResult>> ExecuteAsync(CurrentPrincipal principal, Guid runId, ManifestCommand command, string? sourceAddress, CancellationToken ct)
    {
        _ = (support, runs, jobs, plan, unitOfWork, ingestion, queries, uploads, limits); // skeleton: the classification comes with the implementation
        return Task.FromResult(JobOutcome.Fail<ManifestResult>(JobErrorCodes.InvalidBatch));
    }
}
