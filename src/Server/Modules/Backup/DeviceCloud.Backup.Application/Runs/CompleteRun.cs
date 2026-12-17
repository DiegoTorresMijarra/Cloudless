using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;

namespace DeviceCloud.Backup.Application.Runs;

public sealed record RunStatsView(int Seen, int Unchanged, int Linked, int Uploaded, long UploadedBytes, long LinkedBytes, int Deleted, int DeletionPending, int DeletionNotFound,
    IReadOnlyDictionary<string, int> ErrorsByCode, IReadOnlyDictionary<string, int> WarningsByCode, int SkippedChanging, int NotUploaded, int LateCommits);

/// <summary>The path is <c>&lt;Source&gt;/&lt;path&gt;</c>; <c>Severity</c> is <c>error</c> or <c>warning</c>.</summary>
public sealed record RunIssueView(string Path, string Code, string Severity);

/// <summary><c>Truncated</c> is true when the Run has more errors and warnings than issues stored (the list is capped at <c>RunIssueListMax</c>).</summary>
public sealed record RunReportView(Guid RunId, string State, RunStatsView Stats, IReadOnlyList<RunIssueView> Issues, bool Truncated);

public sealed record ClientIssueInput(string Source, string Path, string Code);

/// <summary>
/// Issue 0119 (backup.md 6.9): completes a Run in <c>Uploading</c> with its report. Ingest is read before the transaction (no transaction crosses modules);
/// inside it the uploads without a result are settled, the counters are computed, the issues are stored and the Job is marked as successful when Q78 allows it;
/// after the commit the <see cref="RunTerminator"/> cancels the uploads, releases the reservation, publishes <c>BackupRunCompleted</c> and audits.
/// </summary>
public sealed class CompleteRun(JobSupport support, IBackupRunRepository runs, IBackupJobRepository jobs, IRunPlanRepository plan, IIngestQueries ingestQueries,
    IBackupUnitOfWork unitOfWork, RunTerminator terminator)
{
    internal const string NotUploadedCode = "not_uploaded";
    private const string CommittedState = "Committed";
    private const int Page = 500;

    private sealed record Done(BackupRun Run, bool Transitioned, string? Code);

    public async Task<JobOutcome<RunReportView>> CompleteAsync(CurrentPrincipal principal, Guid runId, IReadOnlyList<ClientIssueInput>? clientIssues, string? sourceAddress, CancellationToken ct)
    {
        var (run, code) = await RunAccess.FindAsync(support, runs, principal, runId, "runs.complete", sourceAddress, ct);
        if (run is null) return JobOutcome.Fail<RunReportView>(code!);
        var issues = clientIssues ?? [];
        if (issues.Count > support.Settings.RunIssueListMax || issues.Any(i => i is null || i.Source is null || i.Path is null || i.Code is null || !i.Code.StartsWith("client_", StringComparison.Ordinal)))
            return JobOutcome.Fail<RunReportView>(JobErrorCodes.InvalidRequest);

        var actor = JobSupport.ActorOf(principal);
        if (run.State is RunState.Completed or RunState.CompletedWithErrors) return await ReportOfAsync(new Done(run, false, null), actor, sourceAddress, ct);
        if (run.State == RunState.Planning) return JobOutcome.Fail<RunReportView>(JobErrorCodes.PlanNotFinished);
        if (run.IsTerminal) return JobOutcome.Fail<RunReportView>(JobErrorCodes.RunNotActive);

        var committed = await ReadCommittedAsync(run.Id, ct);
        var done = await unitOfWork.ExecuteAsync(innerCt => CompleteInTransactionAsync(run.Id, committed, issues, innerCt), ct);
        return await ReportOfAsync(done, actor, sourceAddress, ct);
    }

    private async Task<JobOutcome<RunReportView>> ReportOfAsync(Done done, DeviceCloud.Audit.Contracts.AuditPrincipal actor, string? sourceAddress, CancellationToken ct)
    {
        if (done.Code is not null) return JobOutcome.Fail<RunReportView>(done.Code);
        await terminator.FinishAsync(new RunEnding(done.Run, done.Transitioned), actor, sourceAddress, ct);
        var stored = await plan.ListIssuesAsync(done.Run.Id, ct);
        return JobOutcome.Ok(RunReports.Of(done.Run, stored));
    }

    /// <summary>Ingest's answer for the uploads of the Run that have no result yet, keyed by <c>UploadId</c> (only the committed ones).</summary>
    private async Task<IReadOnlyDictionary<string, UploadStatus>> ReadCommittedAsync(BackupRunId run, CancellationToken ct)
    {
        var ids = new List<string>();
        long after = 0;
        while (true)
        {
            var page = await plan.ListPendingUploadsAsync(run, after, Page, ct);
            if (page.Count == 0) break;
            ids.AddRange(page.Select(e => e.UploadId!.Value.Value));
            after = page[^1].Seq;
        }
        var found = new Dictionary<string, UploadStatus>(StringComparer.Ordinal);
        for (var i = 0; i < ids.Count; i += Page)
            foreach (var status in await ingestQueries.GetManyAsync(ids.Skip(i).Take(Page).ToList(), ct))
                if (status.State == CommittedState) found[status.UploadId] = status;
        return found;
    }

    private async Task<Done> CompleteInTransactionAsync(BackupRunId id, IReadOnlyDictionary<string, UploadStatus> committed, IReadOnlyList<ClientIssueInput> clientIssues, CancellationToken ct)
    {
        var run = await runs.LockAsync(id, ct);
        if (run is null) return new Done(null!, false, JobErrorCodes.RunNotFound);
        if (run.State is RunState.Completed or RunState.CompletedWithErrors) return new Done(run, false, null);
        if (run.State == RunState.Planning) return new Done(run, false, JobErrorCodes.PlanNotFinished);
        if (run.IsTerminal) return new Done(run, false, JobErrorCodes.RunNotActive);

        var now = support.Now;
        var max = support.Settings.RunIssueListMax;
        var existing = (await plan.ListIssuesAsync(id, ct)).ToList();
        var seen = existing.Select(i => (i.SourceName, i.RelativePath, i.Code)).ToHashSet();
        var room = Math.Max(0, max - existing.Count);
        var added = new List<RunIssue>();
        void Add(string source, string path, string code, IssueSeverity severity)
        {
            if (added.Count >= room || !seen.Add((source, path, code))) return;
            added.Add(new RunIssue { RunId = id, SourceName = source, RelativePath = path, Code = code, Severity = severity, At = now });
        }

        // The uploads without a result: committed in Ingest (lost event) are uploaded, the rest are not uploaded.
        var changed = new List<BackupRunEntry>();
        var notUploaded = new List<BackupRunEntry>();
        long after = 0;
        while (true)
        {
            var pending = await plan.ListPendingUploadsAsync(id, after, Page, ct);
            if (pending.Count == 0) break;
            after = pending[^1].Seq;
            foreach (var entry in pending)
            {
                if (committed.TryGetValue(entry.UploadId!.Value.Value, out var status))
                {
                    entry.State = EntryState.Uploaded;
                    entry.ErrorCode = null;
                    entry.VersionId = status.VersionId ?? entry.VersionId;
                    if (status.NodeId is { } node && node != Guid.Empty) entry.NodeId = new NodeId(node);
                    if (status.Result == "unchanged") run.AddStat("unchanged");
                    else { run.AddStat("uploaded"); run.AddStat("uploadedBytes", status.Size); }
                }
                else
                {
                    entry.State = EntryState.NotUploaded;
                    notUploaded.Add(entry);
                }
                entry.UpdatedAt = now;
                changed.Add(entry);
            }
        }
        if (changed.Count > 0) await plan.UpdateEntriesAsync(changed, ct);

        // The entries with an error or a warning, up to the room left.
        long afterFailed = 0;
        while (added.Count < room)
        {
            var failed = await plan.ListFailedAsync(id, afterFailed, Page, ct);
            if (failed.Count == 0) break;
            afterFailed = failed[^1].Seq;
            foreach (var entry in failed)
                Add(entry.SourceName, entry.RelativePath, entry.ErrorCode!, entry.State == EntryState.Skipped ? IssueSeverity.Warning : IssueSeverity.Error);
        }
        foreach (var entry in notUploaded) Add(entry.SourceName, entry.RelativePath, NotUploadedCode, IssueSeverity.Error);
        var clientErrors = new Dictionary<string, long>(StringComparer.Ordinal);
        var clientWarnings = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var issue in clientIssues)
        {
            var severity = RunReports.ClientSeverityOf(issue.Code);
            var map = severity == IssueSeverity.Error ? clientErrors : clientWarnings;
            map[issue.Code] = map.GetValueOrDefault(issue.Code) + 1;
            Add(issue.Source, issue.Path, issue.Code, severity);
        }
        if (added.Count > 0) await plan.AddIssuesAsync(id, added, max, ct);

        var outcome = await ComputeStatsAsync(run, clientErrors, clientWarnings, ct);
        run.Complete(outcome.HasErrors, now);
        await runs.UpdateAsync(run, ct);

        if (outcome.Successful && await jobs.GetAsync(run.JobId, ct) is { } job)
        {
            job.RecordSuccessfulRun(now);
            await jobs.UpdateAsync(job, ct);
        }
        return new Done(run, true, null);
    }

    private sealed record Outcome(bool HasErrors, bool Successful);

    private async Task<Outcome> ComputeStatsAsync(BackupRun run, Dictionary<string, long> clientErrors, Dictionary<string, long> clientWarnings, CancellationToken ct)
    {
        var tally = await plan.TallyAsync(run.Id, ct);
        long Count(Func<EntryTally, bool> where) => tally.Where(where).Sum(t => (long)t.Count);
        var files = tally.Where(t => t.Kind == EntryKind.File).ToList();
        var unchanged = Count(t => t.Kind == EntryKind.File && t.State == EntryState.Unchanged) + run.Stat("unchanged");
        var linked = Count(t => t.Kind == EntryKind.File && t.State == EntryState.Linked);
        var linkedBytes = files.Where(t => t.State == EntryState.Linked).Sum(t => t.Bytes);
        var skipped = Count(t => t.Kind == EntryKind.File && t.State == EntryState.Skipped);
        var notUploaded = Count(t => t.State == EntryState.NotUploaded);
        var errors = new Dictionary<string, long>(clientErrors, StringComparer.Ordinal);
        var warnings = new Dictionary<string, long>(clientWarnings, StringComparer.Ordinal);
        foreach (var t in tally)
        {
            if (t.State is EntryState.Failed or EntryState.HashMismatch && t.ErrorCode is { } code) errors[code] = errors.GetValueOrDefault(code) + t.Count;
            else if (t.State == EntryState.Skipped && t.ErrorCode is { } warn) warnings[warn] = warnings.GetValueOrDefault(warn) + t.Count;
        }
        if (notUploaded > 0) errors[NotUploadedCode] = errors.GetValueOrDefault(NotUploadedCode) + notUploaded;

        run.SetStat("seen", files.Sum(t => (long)t.Count));
        run.SetStat("unchanged", unchanged);
        run.SetStat("linked", linked);
        run.SetStat("linkedBytes", linkedBytes);
        run.SetStat("deleted", Count(t => t.Kind == EntryKind.Deletion && t.State == EntryState.Deleted));
        run.SetStat("deletionPending", Count(t => t.Kind == EntryKind.Deletion && t.State == EntryState.PendingConfirmation));
        run.SetStat("deletionNotFound", Count(t => t.Kind == EntryKind.Deletion && t.State == EntryState.DeletionNotFound));
        run.SetStat("skippedChanging", skipped);
        run.SetStat("notUploaded", notUploaded);
        run.SetStat("errorsByCode", errors);
        run.SetStat("warningsByCode", warnings);

        var hasErrors = errors.Count > 0 || skipped > 0 || notUploaded > 0;
        if (!hasErrors) return new Outcome(false, true);
        var denied = tally.Any(t => t.ErrorCode == "denied");
        var confirmed = linked > 0 || run.Stat("uploaded") > 0;
        var noNew = files.All(t => t.State == EntryState.Unchanged);
        return new Outcome(true, confirmed || (noNew && !denied));
    }
}
