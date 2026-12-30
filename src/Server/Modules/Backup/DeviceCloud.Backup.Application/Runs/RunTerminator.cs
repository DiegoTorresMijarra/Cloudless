using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>The Run after <see cref="RunTerminator.EndInTransactionAsync"/>; <c>Transitioned</c> is false when it was already terminal.</summary>
public sealed record RunEnding(BackupRun Run, bool Transitioned);

/// <summary>
/// The only way a Run ends without completing (backup.md 6.3 and 6.14): the transition under the lock of the Run, then, after the commit,
/// the idempotent cleanup (uploads, quota reservation), the event, the audit and the mark of the cleanup. Every post-commit step runs on its own:
/// a failure leaves <c>CleanupCompletedAt</c> empty for the sweeper (0123) and a repeat runs only the idempotent cleanup. The event and the audit
/// are at most once: only the call that made the transition sends them.
/// </summary>
public sealed class RunTerminator(IBackupRunRepository runs, IBackupUnitOfWork unitOfWork, IIngestUploads uploads, IStorageIngestion ingestion,
    IBackupEventPublisher events, IAuditLog audit, TimeProvider clock)
{
    public const string HolderKind = "BackupRun";
    /// <summary>The reason sent to Ingest and Storage when the Run completes (it has no <c>EndReason</c>).</summary>
    internal const string CompletedReason = "completed";

    private static Dictionary<string, string> AuditDetails(BackupRun run, string reason)
    {
        var details = new Dictionary<string, string> { ["state"] = run.State.ToString().ToLowerInvariant(), ["jobId"] = run.JobId.Value.ToString() };
        if (run.EndReason is not null) details["endReason"] = reason;
        else
        {
            var s = RunReports.SummaryOf(run);
            details["seen"] = s.Seen.ToString(System.Globalization.CultureInfo.InvariantCulture);
            details["unchanged"] = s.Unchanged.ToString(System.Globalization.CultureInfo.InvariantCulture);
            details["linked"] = s.Linked.ToString(System.Globalization.CultureInfo.InvariantCulture);
            details["uploaded"] = s.Uploaded.ToString(System.Globalization.CultureInfo.InvariantCulture);
            details["errors"] = s.Errors.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return details;
    }

    /// <summary>
    /// Applies the transition under the lock of the Run; needs the transaction of the caller. Null if the Run does not exist. When <paramref name="stillApplies"/>
    /// is given it is evaluated on the locked Run, and a Run for which it is false is left as it is (not transitioned).
    /// </summary>
    public async Task<RunEnding?> EndInTransactionAsync(BackupRunId id, string reason, CancellationToken ct, Func<BackupRun, bool>? stillApplies = null)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return null;
        if (run.IsTerminal || stillApplies?.Invoke(run) == false) return new RunEnding(run, false);
        var now = clock.GetUtcNow();
        switch (EndReasons.StateOf(reason))
        {
            case RunState.Failed: run.Fail(reason, now); break;
            case RunState.Cancelled: run.Cancel(reason, now); break;
            default: run.Abandon(reason, now); break;
        }
        await runs.UpdateAsync(run, ct);
        return new RunEnding(run, true);
    }

    /// <summary>
    /// The steps after the commit; never throws. It takes no token on purpose: the end of the Run is already saved, so a caller that gives up
    /// must not lose the cleanup, the event or the audit.
    /// </summary>
    public async Task FinishAsync(RunEnding ending, AuditPrincipal actor, string? sourceAddress, Func<long, Task>? afterRelease = null)
    {
        var run = ending.Run;
        if (run.CleanupCompletedAt is not null || !run.IsTerminal) return;
        var reason = run.EndReason ?? CompletedReason;
        var clean = true;

        clean &= await StepAsync(async () => await uploads.CancelAsync(run.Id.Value, reason, CancellationToken.None));
        long released = 0;
        clean &= await StepAsync(async () => released = await ingestion.ReleaseQuotaReservationAsync(HolderKind, run.Id.Value, ReleaseReasonOf(reason), CancellationToken.None));
        if (ending.Transitioned)
        {
            if (run.State is RunState.Completed or RunState.CompletedWithErrors)
                await StepAsync(async () => await events.PublishAsync(new BackupRunCompleted(run.Id.Value, run.JobId.Value, run.DeviceId.Value, run.UserId.Value,
                    run.State == RunState.Completed ? BackupRunFinalStatus.Completed : BackupRunFinalStatus.CompletedWithErrors, RunReports.SummaryOf(run)), CancellationToken.None));
            else
            await StepAsync(async () => await events.PublishAsync(new BackupRunFailed(run.Id.Value, run.JobId.Value, run.DeviceId.Value, run.UserId.Value,
                run.State switch { RunState.Cancelled => BackupRunFailureState.Cancelled, RunState.Abandoned => BackupRunFailureState.Abandoned, _ => BackupRunFailureState.Failed },
                reason, SeverityOf(reason)), CancellationToken.None));
            await StepAsync(async () => await audit.RecordAsync(new AuditRecord(clock.GetUtcNow(), actor, BackupAuditActions.RunFinished, AuditOutcome.Succeeded,
                run.DeviceRootNodeId.Value, run.Id.Value,
                AuditDetails(run, reason),
                sourceAddress), CancellationToken.None));
            if (afterRelease is not null) await StepAsync(async () => await afterRelease(released));
        }
        if (!clean) return;

        await StepAsync(async () => await unitOfWork.ExecuteAsync(async t =>
        {
            var locked = await runs.LockAsync(run.Id, t);
            if (locked is null) return false;
            locked.MarkCleanupCompleted(clock.GetUtcNow());
            await runs.UpdateAsync(locked, t);
            return true;
        }, CancellationToken.None));
        run.MarkCleanupCompleted(clock.GetUtcNow());
    }

    /// <summary>Ends the Run in its own transaction and finishes it; true when this call performed the transition, false when it was already terminal or missing.</summary>
    public async Task<bool> TerminateAsync(Guid runId, string reason, AuditPrincipal actor, string? sourceAddress, CancellationToken ct,
        Func<BackupRun, long, Task>? afterRelease = null, Func<BackupRun, bool>? stillApplies = null)
    {
        var ending = await unitOfWork.ExecuteAsync(t => EndInTransactionAsync(new BackupRunId(runId), reason, t, stillApplies), ct);
        if (ending is null) return false;
        await FinishAsync(ending, actor, sourceAddress, afterRelease is null ? null : bytes => afterRelease(ending.Run, bytes));
        return ending.Transitioned;
    }

    /// <summary>The Storage release reason: the reservation of a Run ended with its Space is released as SpaceDeleted, any other end as Completed (the Run no longer needs it).</summary>
    public static string ReleaseReasonOf(string endReason) => endReason == EndReasons.SpaceDeleting ? "SpaceDeleted" : "Completed";

    public static BackupEventSeverity SeverityOf(string reason) =>
        reason is EndReasons.MaxDuration or EndReasons.UserStopped or EndReasons.CancelledBySuperadmin ? BackupEventSeverity.Warning : BackupEventSeverity.Error;

    private static async Task<bool> StepAsync(Func<Task> step)
    {
        try
        {
            await step();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
