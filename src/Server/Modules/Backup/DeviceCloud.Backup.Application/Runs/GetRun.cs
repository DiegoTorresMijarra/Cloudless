#pragma warning disable CS9113 // skeleton (red phase)
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0111: reads a Run; the Device of the Run and its owner in a PWA session (protocolo-backup.md 4.4).</summary>
public sealed class GetRun(JobSupport support, IBackupRunRepository runs)
{
    public Task<JobOutcome<RunView>> GetAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<RunView>(JobErrorCodes.InvalidRequest));
}
