using DeviceCloud.Backup.Application.Jobs;
using System.Text.Json;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Contracts;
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
public sealed record ClosePlanView(string Phase, int? Linked, int? Remaining, int? PendingUploads = null, int? ConvertedToUpload = null, DeletionCounts? Deletions = null);

/// <summary>What became of the accepted deletions once the plan is closed (protocolo-backup.md 4.6).</summary>
public sealed record DeletionCounts(int Trashed, int PendingConfirmation, int NotFound);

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
    IStorageIngestion ingestion, RunTerminator terminator, IIngestUploads uploads, IBackupJobRepository jobs,
    IPendingDeletionRepository pendingDeletions, IBackupEventPublisher events)
{
    private const string HolderKind = "BackupRun";

    public async Task<ClosePlanOutcome> ExecuteAsync(CurrentPrincipal principal, Guid runId, ClosePlanCommand command, string? sourceAddress, CancellationToken ct)
    {
        if (principal.Type != PrincipalType.Device) return ClosePlanOutcome.Fail(JobErrorCodes.InteractiveSessionRequired);
        var settings = support.Settings; // Read once per request (settings.md 7.2): the limits cannot change half-way.
        var (found, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.plan_close", sourceAddress, ct);
        if (found is null) return ClosePlanOutcome.Fail(code!);

        // Step 1 (Backup transaction): compare the declaration with the plan and enter Closing.
        var declared = new PlanCounts(command.BatchCount, command.EntryCount, command.DeletionCount);
        var step = await unitOfWork.ExecuteAsync(innerCt => CloseAsync(new BackupRunId(runId), declared, innerCt), ct);
        if (step.Outcome is { } early) return early;
        // A repeat of a close that already reserved resumes the link phase without touching the reservation (idempotent by holder anyway).
        if (step.Run!.PlanPhase == PlanPhase.Linking) return await LinkPhaseAsync(principal, runId, sourceAddress, settings, ct);

        // Step 2 (Storage, outside any transaction): reserve the bytes of the links and uploads. Idempotent by holder.
        var run = step.Run!;
        var totals = await plan.GetClosingTotalsAsync(run.Id, ct);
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

        // Issue 0121: the active Files of each source with deletions, counted before the links add to them (Q75). Recounted if this step repeats.
        var activeJson = await CountActiveFilesAsync(principal, run, totals.Deletions, ct);

        // Step 3 (Backup transaction): Closing to Linking, recording the reservation.
        var linked = await unitOfWork.ExecuteAsync(innerCt => LinkAsync(new BackupRunId(runId), reservation, totals.ReservedBytes, activeJson, innerCt), ct);
        if (linked.Outcome is { } stopped)
        {
            // The Run ended while Storage was reserving: nothing will consume the reservation.
            if (reservation is not null && stopped.Code == JobErrorCodes.RunNotActive)
                await ingestion.ReleaseQuotaReservationAsync(HolderKind, runId, "Completed", ct);
            return stopped;
        }
        return await LinkPhaseAsync(principal, runId, sourceAddress, settings, ct);
    }

    private sealed record Step(BackupRun? Run, ClosePlanOutcome? Outcome);

    private async Task<Step> CloseAsync(BackupRunId id, PlanCounts declared, CancellationToken ct)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotFound));
        if (run.IsTerminal) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive));
        if (run.PlanPhase == PlanPhase.Done) return new Step(null, ClosePlanOutcome.Ok(await ViewAsync(run, ct)));
        if (run.PlanPhase == PlanPhase.Linking) return new Step(run, null);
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

    private async Task<Step> LinkAsync(BackupRunId id, Guid? reservation, long bytes, string? activeJson, CancellationToken ct)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotFound));
        if (run.IsTerminal) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive));
        if (run.PlanPhase == PlanPhase.Closing)
        {
            run.SetSourceActiveFilesAtClose(activeJson);
            run.BeginLinking(reservation, bytes, support.Now);
            await runs.UpdateAsync(run, ct);
        }
        return new Step(run, null);
    }

    private async Task<string?> CountActiveFilesAsync(CurrentPrincipal principal, BackupRun run, int deletions, CancellationToken ct)
    {
        if (deletions == 0 || run.DeleteModeSnapshot != DeleteMode.Propagate) return null;
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var source in await plan.ListDeletionSourcesAsync(run.Id, ct))
        {
            var folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, source, ct);
            if (folder is FolderResult.Ok ok) counts[source] = await ingestion.CountActiveFilesUnderAsync(ok.FolderNodeId, ct);
        }
        return JsonSerializer.Serialize(counts);
    }

    private async Task<ClosePlanView> ViewAsync(BackupRun run, CancellationToken ct)
    {
        if (run.State == RunState.Uploading || run.PlanPhase == PlanPhase.Done)
        {
            var tally = await plan.TallyAsync(run.Id, ct);
            int Deletions(EntryState state) => tally.Where(t => t.Kind == EntryKind.Deletion && t.State == state).Sum(t => t.Count);
            return new ClosePlanView("uploading", null, null, await plan.CountPendingUploadsAsync(run.Id, ct), run.ConvertedToUpload,
                new DeletionCounts(Deletions(EntryState.Deleted), Deletions(EntryState.PendingConfirmation), Deletions(EntryState.DeletionNotFound)));
        }
        var totals = await plan.GetClosingTotalsAsync(run.Id, ct);
        return new ClosePlanView(run.PlanPhase.ToString().ToLowerInvariant(), totals.LinkedEntries,
            totals.LinkEntries - totals.LinkedEntries + await plan.CountPendingDeletionsAsync(run.Id, ct));
    }

    // ---- Issue 0114: link phase (backup.md 6.6). Storage and Ingest are called outside any Backup transaction; every step is idempotent. ----

    private const string CodeNameConflict = "name_conflict";
    private const string CodeNodeInTrash = "node_in_trash";
    private const string CodeDenied = "denied";

    private async Task<ClosePlanOutcome> LinkPhaseAsync(CurrentPrincipal principal, Guid runId, string? sourceAddress, BackupSettingsSnapshot settings, CancellationToken ct)
    {
        var id = new BackupRunId(runId);

        // Take the lease under the Run lock: only one request creates Versions at a time.
        var begin = await unitOfWork.ExecuteAsync(async innerCt =>
        {
            var run = await runs.LockAsync(id, innerCt);
            if (run is null) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotFound));
            if (run.IsTerminal) return new Step(null, ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive));
            if (run.PlanPhase == PlanPhase.Done) return new Step(null, ClosePlanOutcome.Ok(await ViewAsync(run, innerCt)));
            if (!run.TryTakeLinkLease(support.Now, settings.LinkTimeBudget * 2)) return new Step(null, ClosePlanOutcome.Ok(await ViewAsync(run, innerCt)));
            await runs.UpdateAsync(run, innerCt);
            return new Step(run, null);
        }, ct);
        if (begin.Outcome is { } early) return early;
        var current = begin.Run!;

        var finished = false;
        try
        {
            // The activity of the pass keeps the reservation of the Run alive (backup.md 6.12).
            if (current.QuotaReservationId is { } reservation)
            {
                var extended = await ingestion.ExtendQuotaReservationAsync(reservation, support.Now + settings.RunInactivityTimeout + settings.ReservationExpiryMargin, ct);
                if (extended != QuotaReservationExtendResult.Extended)
                {
                    finished = true;
                    await terminator.TerminateAsync(runId, EndReasons.ReservationReleased, JobSupport.ActorOf(principal), sourceAddress, ct);
                    return ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive);
                }
            }

            var folders = new Dictionary<string, FolderResult>(StringComparer.Ordinal);
            var deadline = support.Now + settings.LinkTimeBudget;
            long after = 0;
            while (support.Now < deadline)
            {
                var batch = await plan.ListLinksAsync(id, after, settings.LinkBatchSize, ct);
                if (batch.Count == 0) break;
                var changed = new List<BackupRunEntry>();
                var issues = new List<RunIssue>();
                var converted = new List<(BackupRunEntry Entry, UploadGrant Grant)>();
                foreach (var entry in batch)
                {
                    if (support.Now >= deadline) break;
                    after = entry.Seq;
                    await LinkOneAsync(principal, current, entry, folders, changed, issues, converted, ct);
                }

                if (converted.Count > 0)
                {
                    var registered = (await uploads.RegisterAsync([.. converted.Select(c => c.Grant)], true, ct))
                        .ToDictionary(r => r.GrantKey, r => r.UploadId, StringComparer.Ordinal);
                    foreach (var (entry, grant) in converted)
                    {
                        entry.Classification = EntryClassification.Upload;
                        entry.UploadId = new UploadId(registered[grant.GrantKey]);
                        entry.UpdatedAt = support.Now;
                        changed.Add(entry);
                    }
                }
                if (changed.Count == 0) continue;

                var count = converted.Count;
                var saved = await unitOfWork.ExecuteAsync(async innerCt =>
                {
                    var run = await runs.LockAsync(id, innerCt);
                    if (run is null || run.IsTerminal) return false;
                    run.TouchActivity(support.Now);
                    run.AddConvertedToUpload(count);
                    await runs.UpdateAsync(run, innerCt);
                    await plan.UpdateEntriesAsync(changed, innerCt);
                    if (issues.Count > 0) await plan.AddIssuesAsync(id, issues, settings.RunIssueListMax, innerCt);
                    return true;
                }, ct);
                if (!saved) { finished = true; return ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive); }
            }

            // Issue 0120: with every link resolved (or the budget spent) the accepted deletions go to the trash, as the Device.
            if (support.Now < deadline && !await TrashDeletionsAsync(principal, current, folders, deadline, sourceAddress, settings, ct))
            {
                finished = true;
                return ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive);
            }

            var totals = await plan.GetClosingTotalsAsync(id, ct);
            if (totals.LinkEntries - totals.LinkedEntries > 0 || await plan.CountPendingDeletionsAsync(id, ct) > 0)
            {
                // Out of time (or a Busy Storage): the lease is released so the repeat continues at once.
                var view = await unitOfWork.ExecuteAsync(async innerCt =>
                {
                    var run = await runs.LockAsync(id, innerCt);
                    if (run is null || run.IsTerminal) return null;
                    run.ReleaseLinkLease();
                    await runs.UpdateAsync(run, innerCt);
                    return await ViewAsync(run, innerCt);
                }, ct);
                finished = true;
                return view is null ? ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive) : ClosePlanOutcome.Ok(view);
            }

            // Every link is resolved: activate the uploads in Ingest (idempotent), then record Uploading. A crash in between is repaired by the repeat.
            await uploads.ActivateAsync(runId, current.QuotaReservationId, ct);
            var done = await unitOfWork.ExecuteAsync(async innerCt =>
            {
                var run = await runs.LockAsync(id, innerCt);
                if (run is null || run.IsTerminal) return null;
                if (run.PlanPhase == PlanPhase.Linking) run.ActivateUploads(support.Now);
                await runs.UpdateAsync(run, innerCt);
                return await ViewAsync(run, innerCt);
            }, ct);
            finished = true;
            return done is null ? ClosePlanOutcome.Fail(JobErrorCodes.RunNotActive) : ClosePlanOutcome.Ok(done);
        }
        finally
        {
            if (!finished) await ReleaseLeaseAsync(id);
        }
    }

    /// <summary>Best effort and independent of the caller's token: a lease that stays is only an expiry of <c>2 x LinkTimeBudget</c> away.</summary>
    private async Task ReleaseLeaseAsync(BackupRunId id)
    {
        try
        {
            await unitOfWork.ExecuteAsync(async innerCt =>
            {
                var run = await runs.LockAsync(id, innerCt);
                if (run is null || run.IsTerminal || run.PlanPhase != PlanPhase.Linking) return false;
                run.ReleaseLinkLease();
                await runs.UpdateAsync(run, innerCt);
                return true;
            }, CancellationToken.None);
        }
        catch (Exception) { }
    }

    private async Task LinkOneAsync(CurrentPrincipal principal, BackupRun run, BackupRunEntry entry, Dictionary<string, FolderResult> folders,
        List<BackupRunEntry> changed, List<RunIssue> issues, List<(BackupRunEntry, UploadGrant)> converted, CancellationToken ct)
    {
        var segments = entry.RelativePath.Split('/');
        var directory = string.Join('/', segments.SkipLast(1).Prepend(entry.SourceName));
        if (!folders.TryGetValue(directory, out var folder))
            folders[directory] = folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, directory, ct);

        switch (folder)
        {
            case FolderResult.Ok ok:
                break;
            case FolderResult.NameConflict: Fail(entry, CodeNameConflict, changed, issues); return;
            case FolderResult.NodeInTrash: Fail(entry, CodeNodeInTrash, changed, issues); return;
            case FolderResult.Denied: Fail(entry, CodeDenied, changed, issues); return;
            case FolderResult.Invalid invalid: Fail(entry, invalid.Code, changed, issues); return;
            default: return; // Busy: it stays Planned for the next pass.
        }

        var parent = ((FolderResult.Ok)folder).FolderNodeId;
        var request = new CommitVersionRequest(parent, segments[^1], entry.Sha256!, entry.Size ?? 0, entry.SourceMTime ?? support.Now, run.DeviceId.Value,
            run.QuotaReservationId, entry.ReservedShareBytes);
        switch (await ingestion.CommitVersionAsync(principal, request, ct))
        {
            case CommitVersionResult.Created created:
                entry.State = EntryState.Linked;
                entry.NodeId = new NodeId(created.NodeId);
                entry.VersionId = created.VersionId;
                entry.UpdatedAt = support.Now;
                changed.Add(entry);
                break;
            case CommitVersionResult.Unchanged or CommitVersionResult.Superseded:
                entry.State = EntryState.Linked;
                entry.UpdatedAt = support.Now;
                changed.Add(entry);
                break;
            case CommitVersionResult.BlobUnavailable:
                converted.Add((entry, new UploadGrant(entry.EntryId.Value + ":link", run.Id.Value, run.DeviceId.Value, run.UserId.Value, run.DeviceRootNodeId.Value,
                    directory, segments[^1], $"{entry.SourceName}/{entry.RelativePath}", entry.Sha256!, entry.Size ?? 0, entry.SourceMTime ?? support.Now,
                    run.QuotaReservationId, entry.ReservedShareBytes)));
                break;
            case CommitVersionResult.NameConflict: Fail(entry, CodeNameConflict, changed, issues); break;
            case CommitVersionResult.NodeInTrash: Fail(entry, CodeNodeInTrash, changed, issues); break;
            case CommitVersionResult.Denied: Fail(entry, CodeDenied, changed, issues); break;
            case CommitVersionResult.QuotaExceeded: Fail(entry, JobErrorCodes.QuotaExceeded, changed, issues); break;
            case CommitVersionResult.Invalid invalid: Fail(entry, invalid.Code, changed, issues); break;
            // Busy: it stays Planned for the next pass.
        }
    }

    // ---- Issue 0120: propagate the accepted deletions to the trash (backup.md 6.6). ----

    private const string CodeNotAFile = "not_a_file";
    private const string CodeOutsideSource = "outside_source";
    private const string CodeIgnoredKeepMode = "ignored_keep_mode";

    /// <summary>Returns false when the Run ended meanwhile. Busy entries stay Planned for the next pass.</summary>
    private async Task<bool> TrashDeletionsAsync(CurrentPrincipal principal, BackupRun run, Dictionary<string, FolderResult> folders, DateTimeOffset deadline,
        string? sourceAddress, BackupSettingsSnapshot settings, CancellationToken ct)
    {
        var id = run.Id;
        long after = 0;
        bool? propagate = null;
        if (run.MassDeletionDecision is null or MassDeletionDecision.None
            && run.DeleteModeSnapshot == DeleteMode.Propagate && await plan.CountPendingDeletionsAsync(id, ct) > 0
            && await jobs.GetAsync(run.JobId, ct) is { DeleteMode: DeleteMode.Propagate })
        {
            // Issue 0121 (Q75): decide once, before any file goes to the trash. A massive Run retains every deletion until the user confirms.
            var decided = await DecideAsync(principal, run, folders, sourceAddress, settings, ct);
            if (decided == Decision.Undecided) return true; // Busy: the deletions stay Planned for the next pass.
            if (decided == Decision.Retained) return true;
        }
        while (support.Now < deadline)
        {
            var batch = await plan.ListDeletionsAsync(id, after, settings.LinkBatchSize, ct);
            if (batch.Count == 0) return true;
            after = batch[^1].Seq;
            // Only read the Job when there is something to delete: the Job may have moved to keep after the Run opened.
            propagate ??= run.DeleteModeSnapshot == DeleteMode.Propagate && await jobs.GetAsync(run.JobId, ct) is { DeleteMode: DeleteMode.Propagate };
            var changed = new List<BackupRunEntry>();
            var issues = new List<RunIssue>();

            if (propagate == false)
            {
                foreach (var entry in batch)
                {
                    entry.State = EntryState.Unchanged;
                    entry.ErrorCode = CodeIgnoredKeepMode;
                    entry.UpdatedAt = support.Now;
                    changed.Add(entry);
                }
            }
            else
            {
                foreach (var group in batch.GroupBy(e => e.SourceName, StringComparer.Ordinal))
                {
                    if (support.Now >= deadline) break;
                    await TrashSourceAsync(principal, run, group.Key, [.. group], folders, changed, issues, ct);
                }
            }
            if (changed.Count == 0) continue;

            var saved = await unitOfWork.ExecuteAsync(async innerCt =>
            {
                var locked = await runs.LockAsync(id, innerCt);
                if (locked is null || locked.IsTerminal) return false;
                locked.TouchActivity(support.Now);
                await runs.UpdateAsync(locked, innerCt);
                await plan.UpdateEntriesAsync(changed, innerCt);
                if (issues.Count > 0) await plan.AddIssuesAsync(id, issues, settings.RunIssueListMax, innerCt);
                return true;
            }, ct);
            if (!saved) return false;
        }
        return true;
    }

    private enum Decision { Applied, Retained, Undecided }

    private async Task<Decision> DecideAsync(CurrentPrincipal principal, BackupRun run, Dictionary<string, FolderResult> folders, string? sourceAddress,
        BackupSettingsSnapshot settings, CancellationToken ct)
    {
        var active = new Dictionary<string, long>(StringComparer.Ordinal);
        if (run.SourceActiveFilesAtClose is { Length: > 0 } stored)
            foreach (var property in JsonDocument.Parse(stored).RootElement.EnumerateObject()) active[property.Name] = property.Value.GetInt64();

        // Resolve every accepted deletion: the Files that exist today are what the user would confirm.
        var resolved = new List<(BackupRunEntry Entry, PathLookup Lookup)>();
        var bySource = new Dictionary<string, int>(StringComparer.Ordinal);
        long after = 0;
        var sources = new Dictionary<string, Guid?>(StringComparer.Ordinal);
        while (true)
        {
            var batch = await plan.ListDeletionsAsync(run.Id, after, settings.LinkBatchSize, ct);
            if (batch.Count == 0) break;
            after = batch[^1].Seq;
            foreach (var group in batch.GroupBy(e => e.SourceName, StringComparer.Ordinal))
            {
                if (!sources.TryGetValue(group.Key, out var node))
                {
                    if (!folders.TryGetValue(group.Key, out var folder))
                        folders[group.Key] = folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, group.Key, ct);
                    if (folder is FolderResult.Ok ok) node = ok.FolderNodeId;
                    else if (folder is FolderResult.NameConflict or FolderResult.NodeInTrash or FolderResult.Denied or FolderResult.Invalid) node = null;
                    else return Decision.Undecided; // Busy
                    sources[group.Key] = node;
                }
                if (node is null) continue; // The normal path fails these entries; they are not files to delete.
                var entries = group.ToList();
                var found = await ingestion.GetCurrentFilesAsync(node.Value, [.. entries.Select(e => e.RelativePath)], ct);
                for (var i = 0; i < entries.Count; i++) resolved.Add((entries[i], found[i]));
                bySource[group.Key] = bySource.GetValueOrDefault(group.Key) + entries.Count;
            }
        }

        var policy = new MassDeletionPolicy(settings.MassDeletionMaxFiles, settings.MassDeletionMaxPercent, settings.MassDeletionMinSourceFiles);
        var massive = policy.IsMassive(active, bySource);
        var created = await unitOfWork.ExecuteAsync<(PendingDeletion? Created, bool Taken)>(async innerCt =>
        {
            var locked = await runs.LockAsync(run.Id, innerCt);
            if (locked is null || locked.IsTerminal) return (null, false);
            if (locked.MassDeletionDecision is not (null or MassDeletionDecision.None)) return (null, false);
            if (!massive)
            {
                locked.SetMassDeletionDecision(MassDeletionDecision.Applied, null);
                await runs.UpdateAsync(locked, innerCt);
                return (null, true);
            }

            var now = support.Now;
            // A newer Run replaces the pending decision of the Job (one Pending per Job); flushed first because of the unique partial index.
            if (await pendingDeletions.FindPendingByJobAsync(locked.JobId, innerCt) is { } previous)
            {
                previous.State = PendingDeletionState.Superseded;
                previous.DecidedAt = now;
                await pendingDeletions.UpdateAsync(previous, innerCt);
            }
            var pending = new PendingDeletion
            {
                Id = new PendingDeletionId(Guid.NewGuid()), JobId = locked.JobId, RunId = locked.Id, DeviceId = locked.DeviceId, UserId = locked.UserId,
                State = PendingDeletionState.Pending, CreatedAt = now, ExpiresAt = now.AddDays(settings.PendingDeletionExpiryDays),
            };
            var items = new List<PendingDeletionItem>();
            var changed = new List<BackupRunEntry>();
            var issues = new List<RunIssue>();
            foreach (var (entry, lookup) in resolved)
            {
                switch (lookup)
                {
                    case PathLookup.File file:
                        items.Add(new PendingDeletionItem { PendingDeletionId = pending.Id, Seq = items.Count, NodeId = new NodeId(file.NodeId), SourceName = entry.SourceName, RelativePath = entry.RelativePath });
                        entry.NodeId = new NodeId(file.NodeId);
                        Finish(entry, EntryState.PendingConfirmation, changed);
                        break;
                    case PathLookup.Missing: Finish(entry, EntryState.DeletionNotFound, changed); break;
                    default: Skip(entry, CodeNotAFile, changed, issues); break;
                }
            }
            pending.FileCount = items.Count;
            await pendingDeletions.AddAsync(pending, items, innerCt);
            locked.SetMassDeletionDecision(MassDeletionDecision.Pending, pending.Id);
            locked.TouchActivity(now);
            await runs.UpdateAsync(locked, innerCt);
            if (changed.Count > 0) await plan.UpdateEntriesAsync(changed, innerCt);
            if (issues.Count > 0) await plan.AddIssuesAsync(run.Id, issues, settings.RunIssueListMax, innerCt);
            return (pending, true);
        }, ct);

        if (created.Created is { } made)
        {
            try
            {
                await events.PublishAsync(new MassDeletionPendingConfirmation(made.Id.Value, made.JobId.Value, made.DeviceId.Value, made.UserId.Value, made.FileCount, made.ExpiresAt), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
            await support.RunAuditAsync(JobSupport.ActorOf(principal), BackupAuditActions.DeletionPending, run.DeviceRootNodeId.Value, made.Id.Value,
                new Dictionary<string, string> { ["runId"] = run.Id.Value.ToString(), ["jobId"] = made.JobId.Value.ToString(), ["fileCount"] = made.FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                sourceAddress, ct);
            return Decision.Retained;
        }
        return created.Taken ? Decision.Applied : (massive ? Decision.Retained : Decision.Applied);
    }

    private async Task TrashSourceAsync(CurrentPrincipal principal, BackupRun run, string source, List<BackupRunEntry> entries, Dictionary<string, FolderResult> folders,
        List<BackupRunEntry> changed, List<RunIssue> issues, CancellationToken ct)
    {
        if (!folders.TryGetValue(source, out var folder))
            folders[source] = folder = await ingestion.EnsureFolderPathAsync(principal, run.DeviceRootNodeId.Value, source, ct);
        string? code = folder switch
        {
            FolderResult.Ok => null,
            FolderResult.NameConflict => CodeNameConflict,
            FolderResult.NodeInTrash => CodeNodeInTrash,
            FolderResult.Denied => CodeDenied,
            FolderResult.Invalid invalid => invalid.Code,
            _ => string.Empty, // Busy: they stay Planned.
        };
        if (code is not null)
        {
            if (code.Length > 0) foreach (var entry in entries) Fail(entry, code, changed, issues);
            return;
        }

        var sourceNode = ((FolderResult.Ok)folder).FolderNodeId;
        var found = await ingestion.GetCurrentFilesAsync(sourceNode, [.. entries.Select(e => e.RelativePath)], ct);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            switch (found[i])
            {
                case PathLookup.Missing: Finish(entry, EntryState.DeletionNotFound, changed); break;
                case PathLookup.NotAFile: Skip(entry, CodeNotAFile, changed, issues); break;
                case PathLookup.File file:
                    switch (await ingestion.TrashFileUnderAsync(principal, file.NodeId, sourceNode, ct))
                    {
                        case TrashFileResult.Trashed:
                            entry.NodeId = new NodeId(file.NodeId);
                            Finish(entry, EntryState.Deleted, changed);
                            break;
                        case TrashFileResult.NotFound or TrashFileResult.AlreadyInTrash: Finish(entry, EntryState.DeletionNotFound, changed); break;
                        case TrashFileResult.NotAFile: Skip(entry, CodeNotAFile, changed, issues); break;
                        case TrashFileResult.OutsideAncestor: Skip(entry, CodeOutsideSource, changed, issues); break;
                        case TrashFileResult.Denied: Fail(entry, CodeDenied, changed, issues); break;
                        // Busy: it stays Planned for the next pass.
                    }
                    break;
            }
        }
    }

    private void Finish(BackupRunEntry entry, EntryState state, List<BackupRunEntry> changed)
    {
        entry.State = state;
        entry.UpdatedAt = support.Now;
        changed.Add(entry);
    }

    private void Skip(BackupRunEntry entry, string code, List<BackupRunEntry> changed, List<RunIssue> issues)
    {
        entry.State = EntryState.Skipped;
        entry.ErrorCode = code;
        entry.UpdatedAt = support.Now;
        changed.Add(entry);
        issues.Add(new RunIssue { RunId = entry.RunId, SourceName = entry.SourceName, RelativePath = entry.RelativePath, Code = code, Severity = IssueSeverity.Warning, At = support.Now });
    }

    private void Fail(BackupRunEntry entry, string code, List<BackupRunEntry> changed, List<RunIssue> issues)
    {
        entry.State = EntryState.Failed;
        entry.ErrorCode = code;
        entry.UpdatedAt = support.Now;
        changed.Add(entry);
        issues.Add(new RunIssue { RunId = entry.RunId, SourceName = entry.SourceName, RelativePath = entry.RelativePath, Code = code, Severity = IssueSeverity.Error, At = support.Now });
    }
}
