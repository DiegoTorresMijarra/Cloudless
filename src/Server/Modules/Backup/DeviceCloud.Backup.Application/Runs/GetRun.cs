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

    /// <summary>Like <see cref="FindAsync"/> but a manager (admin with the owner assigned, or the superadmin) also sees the Run; the relation says how.</summary>
    public static async Task<(BackupRun? Run, RunRelation Relation, string? Code)> FindForViewAsync(JobSupport support, IBackupRunRepository runs,
        IAdministrationScope scope, CurrentPrincipal principal, Guid runId, string operation, string? sourceAddress, CancellationToken ct)
    {
        _ = scope;
        var (run, code) = await FindAsync(support, runs, principal, runId, operation, sourceAddress, ct);
        return (run, principal.Type == PrincipalType.Device ? RunRelation.Device : RunRelation.Owner, code);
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

    /// <summary>The Run with its stats, for the PWA.</summary>
    public Task<JobOutcome<RunDetailView>> GetDetailAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(JobOutcome.Fail<RunDetailView>(JobErrorCodes.RunNotFound));
}

/// <summary>A Run with its statistics (issue 0127).</summary>
public sealed record RunDetailView(RunView Run, RunStatsView Stats);
