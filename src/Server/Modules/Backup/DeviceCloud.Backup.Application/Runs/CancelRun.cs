using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>Issue 0111: cancels or fails a Run, by the Device (idempotent) or by its owner from the PWA (protocolo-backup.md 4.11).</summary>
public sealed class CancelRun(JobSupport support, IBackupRunRepository runs, RunTerminator terminator, IAdministrationScope scope)
{
    public async Task<JobOutcome<bool>> CancelAsync(CurrentPrincipal principal, Guid runId, bool failed, string? sourceAddress, CancellationToken ct)
    {
        var (run, relation, code) = await RunAccess.FindForViewAsync(support, runs, scope, principal, runId, "runs.cancel", sourceAddress, ct);
        if (run is null) return JobOutcome.Fail<bool>(code!);
        if (relation == RunRelation.Manager)
        {
            await support.DeniedAsync(principal, "runs.cancel", JobErrorCodes.RunNotManageable, run.DeviceRootNodeId.Value, runId, sourceAddress, ct);
            return JobOutcome.Fail<bool>(JobErrorCodes.RunNotManageable);
        }

        var byDevice = principal.Type == PrincipalType.Device;
        var bySuperadmin = relation == RunRelation.Superadmin;
        var reason = bySuperadmin ? EndReasons.CancelledBySuperadmin : byDevice && failed ? EndReasons.AgentReportedFailure : EndReasons.UserStopped;
        // A terminal Run is a no-op for the agent (its own cleanup is retried) and run_not_active for the PWA.
        var done = await terminator.TerminateAsync(runId, reason, JobSupport.ActorOf(principal), sourceAddress, ct,
            bySuperadmin ? (ended, bytes) => support.SuperadminCancelAuditAsync(principal, ended, bytes, sourceAddress, CancellationToken.None) : null);
        return done || byDevice ? JobOutcome.Ok(true) : JobOutcome.Fail<bool>(JobErrorCodes.RunNotActive);
    }
}
