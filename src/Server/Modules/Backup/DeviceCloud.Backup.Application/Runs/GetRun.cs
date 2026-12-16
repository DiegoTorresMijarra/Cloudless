using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What a principal may do with a Run it names (protocolo-backup.md 4.4 and 4.11).</summary>
internal static class RunAccess
{
    /// <summary>
    /// The Run when the principal may see it: the Device of the Run, or its owner in a PWA session. A Token or an OAuth session is
    /// <c>interactive_session_required</c>; anyone else is <c>run_not_found</c> and audited (admin access is 0127).
    /// </summary>
    public static async Task<(BackupRun? Run, string? Code)> FindAsync(JobSupport support, IBackupRunRepository runs, CurrentPrincipal principal, Guid runId,
        string operation, string? sourceAddress, CancellationToken ct)
    {
        var device = principal is { Type: PrincipalType.Device, SessionKind: SessionKind.Device };
        var pwa = principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa };
        if (!device && !pwa) return (null, JobErrorCodes.InteractiveSessionRequired);

        var run = await runs.GetAsync(new BackupRunId(runId), ct);
        if (run is null) return (null, JobErrorCodes.RunNotFound);
        var allowed = device ? run.DeviceId.Value == principal.PrincipalId : run.UserId.Value == principal.UserId;
        if (allowed) return (run, null);
        await support.DeniedAsync(principal, operation, JobErrorCodes.RunNotFound, run.DeviceRootNodeId.Value, runId, sourceAddress, ct);
        return (null, JobErrorCodes.RunNotFound);
    }
}

/// <summary>Issue 0111: reads a Run; the Device of the Run and its owner in a PWA session (protocolo-backup.md 4.4).</summary>
public sealed class GetRun(JobSupport support, IBackupRunRepository runs)
{
    public async Task<JobOutcome<RunView>> GetAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct)
    {
        var (run, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.get", sourceAddress, ct);
        return run is null ? JobOutcome.Fail<RunView>(code!) : JobOutcome.Ok(RunViews.Of(run, false, false));
    }
}
