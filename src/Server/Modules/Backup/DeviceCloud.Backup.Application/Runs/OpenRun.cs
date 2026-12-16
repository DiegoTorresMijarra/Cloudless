#pragma warning disable CS9113 // skeleton (red phase)
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0111: opens a Run of a Job of the Device, or resumes the active one (protocolo-backup.md 4.3, backup.md 6.3).</summary>
public sealed class OpenRun(JobSupport support, IBackupJobRepository jobs, IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IBackupDeviceLock deviceLock, RunTerminator terminator)
{
    public Task<JobOutcome<RunView>> OpenAsync(CurrentPrincipal principal, OpenRunCommand command, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<RunView>(JobErrorCodes.InvalidRequest));
}
