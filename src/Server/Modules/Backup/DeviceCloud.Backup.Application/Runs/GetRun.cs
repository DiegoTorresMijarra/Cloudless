using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>How a principal relates to a Run it reads (issue 0127).</summary>
internal enum RunRelation { Device, Owner, Manager, Superadmin }

/// <summary>What a principal may do with a Run it names (protocolo-backup.md 4.4 and 4.11).</summary>
internal static class RunAccess
{
    /// <summary>
    /// The Run when the principal may see it: the Device of the Run, or its owner in a PWA session. A Token or an OAuth session is
    /// <c>interactive_session_required</c>; anyone else is <c>run_not_found</c> and audited. Used by the agent endpoints.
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

    /// <summary>True when the principal is an admin with the owner assigned, or the superadmin, in a PWA session (never for the owner themselves).</summary>
    internal static async Task<bool> ManagesAsync(IAdministrationScope scope, CurrentPrincipal principal, Guid ownerUserId, CancellationToken ct) =>
        principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa, Role: GlobalRole.Admin or GlobalRole.Superadmin }
        && ownerUserId != principal.UserId
        && await scope.CanManageUserAsync(principal, ownerUserId, ct);

    /// <summary>
    /// Like <see cref="FindAsync"/> but a manager (admin with the owner assigned, or the superadmin) also sees the Run; the relation says how. With
    /// <paramref name="allowAi"/>, an AI credential sees the Runs of its user whose DeviceRoot it can read.
    /// </summary>
    public static async Task<(BackupRun? Run, RunRelation Relation, string? Code)> FindForViewAsync(JobSupport support, IBackupRunRepository runs,
        IAdministrationScope scope, CurrentPrincipal principal, Guid runId, string operation, string? sourceAddress, CancellationToken ct, bool allowAi = false)
    {
        var device = principal is { Type: PrincipalType.Device, SessionKind: SessionKind.Device };
        var pwa = principal is { Type: PrincipalType.User, SessionKind: SessionKind.Pwa };
        var ai = allowAi && AiAccess.IsAi(principal);
        if (!device && !pwa && !ai) return (null, RunRelation.Owner, JobErrorCodes.InteractiveSessionRequired);

        var run = await runs.GetAsync(new BackupRunId(runId), ct);
        if (run is null) return (null, RunRelation.Owner, JobErrorCodes.RunNotFound);
        if (ai)
        {
            if (run.UserId.Value == principal.UserId
                && await support.AuthorizeAsync(principal, NodeActions.Read, run.DeviceRootNodeId.Value, ct) is AuthorizationDecision.Allowed)
                return (run, RunRelation.Owner, null);
        }
        else if (device) 
        {
            if (run.DeviceId.Value == principal.PrincipalId) return (run, RunRelation.Device, null);
        }
        else if (run.UserId.Value == principal.UserId) return (run, RunRelation.Owner, null);
        else if (await ManagesAsync(scope, principal, run.UserId.Value, ct))
            return (run, principal.Role == GlobalRole.Superadmin ? RunRelation.Superadmin : RunRelation.Manager, null);

        await support.DeniedAsync(principal, operation, JobErrorCodes.RunNotFound, run.DeviceRootNodeId.Value, runId, sourceAddress, ct);
        return (null, RunRelation.Owner, JobErrorCodes.RunNotFound);
    }
}

/// <summary>Issue 0111: reads a Run; the Device of the Run and its owner in a PWA session (protocolo-backup.md 4.4). Issue 0127 adds the managers.</summary>
public sealed class GetRun(JobSupport support, IBackupRunRepository runs, IAdministrationScope scope)
{
    public async Task<JobOutcome<RunView>> GetAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct)
    {
        var (run, _, code) = await RunAccess.FindForViewAsync(support, runs, scope, principal, runId, "runs.get", sourceAddress, ct);
        return run is null ? JobOutcome.Fail<RunView>(code!) : JobOutcome.Ok(RunViews.Of(run, false, false));
    }

    /// <summary>The Run with its stats, for the PWA and the AI credentials.</summary>
    public async Task<JobOutcome<RunDetailView>> GetDetailAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct)
    {
        var (run, _, code) = await RunAccess.FindForViewAsync(support, runs, scope, principal, runId, "runs.get", sourceAddress, ct, allowAi: true);
        return run is null ? JobOutcome.Fail<RunDetailView>(code!) : JobOutcome.Ok(new RunDetailView(RunViews.Of(run, false, false), RunReports.StatsOf(run)));
    }
}

/// <summary>A Run with its statistics (issue 0127).</summary>
public sealed record RunDetailView(RunView Run, RunStatsView Stats);
