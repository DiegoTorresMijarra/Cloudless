using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

/// <summary>What the Agent declares when it closes the plan (protocolo-backup.md 4.6).</summary>
public sealed record ClosePlanCommand(int BatchCount, int EntryCount, int DeletionCount);

public sealed record PlanCounts(int BatchCount, int EntryCount, int DeletionCount);

public sealed record ShortfallView(string Scope, long RequiredBytes, long AvailableBytes, long MissingBytes);

/// <summary>The phase after the close: <c>linking</c> (or <c>uploading</c> when a repeat arrives later) with the progress of the links.</summary>
public sealed record ClosePlanView(string Phase, int? Linked, int? Remaining, int? PendingUploads = null, int? ConvertedToUpload = null);

/// <summary>
/// The result of the close: the view, or a code with its details (<c>plan_incomplete</c> carries both counts, <c>quota_exceeded</c> its shortfalls).
/// </summary>
public sealed record ClosePlanOutcome(ClosePlanView? Value, string? Code, PlanCounts? Expected = null, PlanCounts? Received = null, IReadOnlyList<ShortfallView>? Shortfalls = null)
{
    public bool IsOk => Code is null;
    public static ClosePlanOutcome Ok(ClosePlanView view) => new(view, null);
    public static ClosePlanOutcome Fail(string code) => new(null, code);
}

/// <summary>
/// Issue 0113: closes the plan and reserves the quota of the whole Run (backup.md 6.5 and 6.14). There is no transaction across modules: Closing is
/// committed in Backup, then Storage reserves (idempotent by holder), then Linking is committed. A repeat resumes from wherever the previous one stopped.
/// </summary>
public sealed class ClosePlan(JobSupport support, IBackupRunRepository runs, IRunPlanRepository plan, IBackupUnitOfWork unitOfWork,
    IStorageIngestion ingestion, RunTerminator terminator, IIngestUploads uploads)
{
    private IIngestUploads Uploads => uploads;
    private const string HolderKind = "BackupRun";

    public async Task<ClosePlanOutcome> ExecuteAsync(CurrentPrincipal principal, Guid runId, ClosePlanCommand command, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.Device) return ClosePlanOutcome.Fail(JobErrorCodes.InteractiveSessionRequired);
        var (found, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.plan_close", sourceAddress, ct);
        if (found is null) return ClosePlanOutcome.Fail(code!);

        // Step 1 (Backup transaction): compare the declaration with the plan and enter Closing.
        var declared = new PlanCounts(command.BatchCount, command.EntryCount, command.DeletionCount);
        var step = await unitOfWork.ExecuteAsync(innerCt => CloseAsync(new BackupRunId(runId), declared, innerCt), ct);
        if (step.Outcome is { } early) return early;

        // Step 2 (Storage, outside any transaction): reserve the bytes of the links and uploads. Idempotent by holder.
        var run = step.Run!;
        var totals = await plan.GetClosingTotalsAsync(run.Id, ct);
        var settings = support.Settings;
        Guid? reservation = null;
        if (totals.ReservedBytes > 0)
        {
            var expiresAt = support.Now + settings.RunInactivityTimeout + settings.ReservationExpiryMargin;
            var result = await ingestion.ReserveQuotaAsync(
                new QuotaReservationRequest(HolderKind, runId, run.SpaceId.Value, run.UserId.Value, totals.ReservedBytes, expiresAt), ct);
            switch (result)
            {
                case QuotaReservationResult.Reserved reserved:
                    reservation = reserved.ReservationId;
                    break;
                case QuotaReservationResult.Insufficient insufficient:
                    await terminator.TerminateAsync(runId, EndReasons.QuotaExceeded, JobSupport.ActorOf(principal), sourceAddress, ct);
                    return new ClosePlanOutcome(null, JobErrorCodes.QuotaExceeded, Shortfalls: [.. insufficient.Shortfalls.Select(s => new ShortfallView(s.Scope, s.RequiredBytes, s.AvailableBytes, s.MissingBytes))]);
                case QuotaReservationResult.SpaceDeleting:
                    await terminator.TerminateAsync(runId, EndReasons.SpaceDeleting, JobSupport.ActorOf(principal), sourceAddress, ct);
                    return ClosePlanOutcome.Fail(JobErrorCodes.SpaceDeleting);
                case QuotaReservationResult.Released:
                    await terminator.TerminateAsync(runId, EndReasons.ReservationReleased, JobSupport.ActorOf(principal), sourceAddress, ct);
                    return ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive);
                default:
                    return ClosePlanOutcome.Fail(JobErrorCodes.BackupBusy);
            }
        }

        // Step 3 (Backup transaction): Closing to Linking, recording the reservation.
        var linked = await unitOfWork.ExecuteAsync(innerCt => LinkAsync(new BackupRunId(runId), reservation, totals.ReservedBytes, innerCt), ct);
        if (linked.Outcome is { } stopped)
        {
            // The Run ended while Storage was reserving: nothing will consume the reservation.
            if (reservation is not null && stopped.Code == JobErrorCodes.RunNotActive)
                await ingestion.ReleaseQuotaReservationAsync(HolderKind, runId, "Completed", ct);
            return stopped;
        }
        return ClosePlanOutcome.Ok(await ViewAsync(linked.Run!, ct));
    }

    private sealed record Step(BackupRun? Run, ClosePlanOutcome? Outcome);

    private async Task<Step> CloseAsync(BackupRunId id, PlanCounts declared, CancellationToken ct)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotFound));
        if (run.IsTerminal) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive));
        if (run.PlanPhase is PlanPhase.Linking or PlanPhase.Done) return new Step(null, ClosePlanOutcome.Ok(await ViewAsync(run, ct)));
        if (run.PlanPhase == PlanPhase.Open)
        {
            var totals = await plan.GetClosingTotalsAsync(id, ct);
            var received = new PlanCounts(totals.Batches, totals.Entries, totals.Deletions);
            if (received != declared) return new Step(null, new ClosePlanOutcome(null, JobErrorCodes.PlanIncomplete, declared, received));
            run.BeginClosing(declared.BatchCount, declared.EntryCount, declared.DeletionCount, support.Now);
            await runs.UpdateAsync(run, ct);
        }
        return new Step(run, null);
    }

    private async Task<Step> LinkAsync(BackupRunId id, Guid? reservation, long bytes, CancellationToken ct)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotFound));
        if (run.IsTerminal) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive));
        if (run.PlanPhase == PlanPhase.Closing)
        {
            run.BeginLinking(reservation, bytes, support.Now);
            await runs.UpdateAsync(run, ct);
        }
        return new Step(run, null);
    }

    private async Task<ClosePlanView> ViewAsync(BackupRun run, CancellationToken ct)
    {
        var totals = await plan.GetClosingTotalsAsync(run.Id, ct);
        var phase = run.State == RunState.Uploading || run.PlanPhase == PlanPhase.Done ? "uploading" : run.PlanPhase.ToString().ToLowerInvariant();
        return new ClosePlanView(phase, totals.LinkedEntries, totals.LinkEntries - totals.LinkedEntries);
    }
}
