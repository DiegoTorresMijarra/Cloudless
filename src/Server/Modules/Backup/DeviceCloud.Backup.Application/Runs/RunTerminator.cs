#pragma warning disable CS9113 // skeleton (red phase)
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>The Run after <see cref="RunTerminator.EndInTransactionAsync"/>; <c>Transitioned</c> is false when it was already terminal.</summary>
public sealed record RunEnding(BackupRun Run, bool Transitioned);

/// <summary>
/// The only way a Run ends without completing (backup.md 6.3 and 6.14): the transition under the lock of the Run, then, after the commit,
/// the idempotent cleanup (uploads, quota reservation), the event, the audit and the mark of the cleanup.
/// </summary>
public sealed class RunTerminator(IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IIngestUploads uploads, IStorageIngestion ingestion,
    IBackupEventPublisher events, IAuditLog audit, TimeProvider clock)
{
    public Task<RunEnding?> EndInTransactionAsync(BackupRunId id, string reason, CancellationToken ct) => Task.FromResult<RunEnding?>(null);

    public Task FinishAsync(RunEnding ending, AuditPrincipal actor, string? sourceAddress, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Ends the Run in its own transaction and finishes it; true when this call performed the transition, false when it was already terminal or missing.</summary>
    public Task<bool> TerminateAsync(Guid runId, string reason, AuditPrincipal actor, string? sourceAddress, CancellationToken ct) => Task.FromResult(false);
}
