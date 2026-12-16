#pragma warning disable CS9113 // skeleton (red phase)
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0111: cancels or fails a Run, by the Device (idempotent) or by its owner from the PWA (protocolo-backup.md 4.11).</summary>
public sealed class CancelRun(JobSupport support, IBackupRunRepository runs, RunTerminator terminator)
{
    public Task<JobOutcome<bool>> CancelAsync(CurrentPrincipal principal, Guid runId, bool failed, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<bool>(JobErrorCodes.InvalidRequest));
}
