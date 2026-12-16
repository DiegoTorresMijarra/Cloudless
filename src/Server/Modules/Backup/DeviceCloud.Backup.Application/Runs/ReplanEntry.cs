using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>The body of <c>POST /api/backup/runs/{id}/replans</c> (protocolo-backup.md 4.10).</summary>
public sealed record ReplanCommand(Guid EntryId, long Size, string? Mtime, string? Sha256);

/// <summary>The new classification: <c>unchanged</c>, <c>link</c>, <c>upload</c> (with its <c>UploadId</c>) or <c>skipped</c> (with <c>Code</c>).</summary>
public sealed record ReplanResult(string Result, string? UploadId = null, string? Code = null);

/// <summary>Issue 0118 (skeleton).</summary>
public sealed class ReplanEntry(JobSupport support, IBackupRunRepository runs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork, IStorageIngestion ingestion,
    IIngestUploads uploads, IIngestQueries ingestQueries, IBackupLimits limits)
{
    private object[] Deps => [support, runs, plan, unitOfWork, ingestion, uploads, ingestQueries, limits];

    public Task<JobOutcome<ReplanResult>> ExecuteAsync(CurrentPrincipal principal, Guid runId, ReplanCommand command, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<ReplanResult>(JobErrorCodes.EntryNotReplannable));
}
