using ClientIssueCodes = DeviceCloud.Contracts.Backup.V1.ClientIssueCodes;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Ingest.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0119 (backup.md 6.9): completing the Run with its report and its events.</summary>
public sealed class CompleteRunTests
{
    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public MemoryPlan Plan { get; } = new();
        public BackupJob Job { get; private set; } = null!;
        public BackupRun Run { get; private set; } = null!;
        private readonly BatchId batch = new(Guid.NewGuid());

        public async Task InitAsync(bool uploading = true)
        {
            Job = await World.StoredJobAsync();
            Run = BackupRun.Open(BackupRunId.New(), Job, RunTrigger.Manual, 1, JobWorld.Now.AddMinutes(-5));
            if (uploading)
            {
                Run.BeginClosing(JobWorld.Now.AddMinutes(-4));
                Run.BeginLinking(Guid.NewGuid(), 100, JobWorld.Now.AddMinutes(-3));
                Run.ActivateUploads(JobWorld.Now.AddMinutes(-2));
            }
            World.Runs.Stored.Add(Run);
            Plan.Batches.Add(new BackupRunBatch { RunId = Run.Id, BatchId = batch, EntryCount = 1, ReceivedAt = JobWorld.Now });
        }

        public BackupRunEntry Add(EntryState state, string name, EntryClassification cls = EntryClassification.Upload, string? error = null, string? uploadId = null,
            EntryKind kind = EntryKind.File)
        {
            var e = new BackupRunEntry
            {
                RunId = Run.Id, EntryId = new EntryId(Guid.NewGuid()), Seq = Plan.Entries.Count + 1, BatchId = batch, Kind = kind, SourceName = "DCIM",
                RelativePath = name, NormalizedKey = new NormalizedKey(name + Plan.Entries.Count), Size = 10, Classification = cls, Sha256 = new string('a', 64),
                SourceMTime = JobWorld.Now.AddDays(-1), State = state, ErrorCode = error, ReservedShareBytes = 10,
                UploadId = uploadId is null ? null : new UploadId(uploadId),
            };
            Plan.Entries.Add(e);
            return e;
        }

        public void Committed(string uploadId, string result = "created") =>
            World.IngestStatuses = ids => [.. ids.Where(i => i == uploadId || World.CommittedIds.Contains(i)).Select(i =>
                new UploadStatus(i, Guid.NewGuid(), "g", "Committed", 10, 10, result, Guid.NewGuid(), Guid.NewGuid(), null, null, false))];

        public Task<JobOutcome<RunReportView>> CompleteAsync(params ClientIssueInput[] client) =>
            World.Complete(Plan).CompleteAsync(World.DevicePrincipal, Run.Id.Value, client, "10.0.0.1", default);
    }

    [Fact]
    public async Task A_lost_access_to_a_source_is_an_error_with_the_name_of_the_source_and_no_path()
    {
        var r = new Rig();
        await r.InitAsync();

        var outcome = await r.CompleteAsync(new ClientIssueInput("Cámara y galería", "", ClientIssueCodes.ClientSourceAccessLost));

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Equal(1, outcome.Value.Stats.ErrorsByCode["client_source_access_lost"]);
        Assert.Contains(outcome.Value.Issues, i => i is { Path: "Cámara y galería", Code: "client_source_access_lost", Severity: "error" });
    }

    [Fact]
    public async Task A_Run_without_errors_completes_with_its_counters_releases_the_reservation_publishes_the_event_and_audits()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Unchanged, "u1", EntryClassification.Unchanged);
        r.Add(EntryState.Unchanged, "u2", EntryClassification.Unchanged);
        for (var i = 0; i < 3; i++) r.Add(EntryState.Linked, "l" + i, EntryClassification.Link);
        r.Add(EntryState.Uploaded, "n1");
        r.Add(EntryState.Uploaded, "n2");
        r.Run.AddStat("uploaded", 2);
        r.Run.AddStat("uploadedBytes", 20);

        var outcome = await r.CompleteAsync();

        Assert.True(outcome.IsOk, outcome.Code);
        var report = outcome.Value!;
        Assert.Equal("completed", report.State);
        Assert.Equal((7, 2, 3, 2, 20L), (report.Stats.Seen, report.Stats.Unchanged, report.Stats.Linked, report.Stats.Uploaded, report.Stats.UploadedBytes));
        Assert.Equal(30L, report.Stats.LinkedBytes);
        Assert.Empty(report.Issues);
        Assert.Equal(RunState.Completed, r.Run.State);
        Assert.Equal(JobWorld.Now, r.Job.LastSuccessfulRunAt);
        Assert.Contains(("BackupRun", r.Run.Id.Value, "Completed"), r.World.Released);
        Assert.Contains(r.World.CancelledUploads, c => c.Correlation == r.Run.Id.Value);
        var completed = Assert.IsType<BackupRunCompleted>(Assert.Single(r.World.Events.Published));
        Assert.Equal(BackupRunFinalStatus.Completed, completed.Status);
        Assert.Equal(7, completed.Stats.Seen);
        var audit = Assert.Single(r.World.Audit.Records);
        Assert.Equal(BackupAuditActions.RunFinished, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.NotNull(r.Run.CleanupCompletedAt);
    }

    [Fact]
    public async Task Errors_skips_unfinished_uploads_and_client_issues_complete_with_errors_and_four_issues()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Failed, "clash.txt", EntryClassification.Link, "name_conflict");
        r.Add(EntryState.Skipped, "busy.db", EntryClassification.Upload, "file_changing");
        r.Add(EntryState.Uploaded, "ok.txt");
        var pending = r.Add(EntryState.Uploading, "big.iso", uploadId: "up-9");
        r.Run.AddStat("uploaded");

        var outcome = await r.CompleteAsync(new ClientIssueInput("DCIM", "locked.bin", "client_unreadable"));

        Assert.True(outcome.IsOk, outcome.Code);
        var report = outcome.Value!;
        Assert.Equal("completed_with_errors", report.State);
        Assert.Equal(EntryState.NotUploaded, pending.State);
        Assert.Equal(1, report.Stats.NotUploaded);
        Assert.Equal(1, report.Stats.SkippedChanging);
        Assert.Equal(4, report.Issues.Count);
        Assert.Contains(report.Issues, i => i is { Path: "DCIM/clash.txt", Code: "name_conflict", Severity: "error" });
        Assert.Contains(report.Issues, i => i is { Path: "DCIM/busy.db", Code: "file_changing", Severity: "warning" });
        Assert.Contains(report.Issues, i => i is { Path: "DCIM/big.iso", Code: "not_uploaded", Severity: "error" });
        Assert.Contains(report.Issues, i => i is { Path: "DCIM/locked.bin", Code: "client_unreadable", Severity: "error" });
        Assert.Equal(1, report.Stats.ErrorsByCode["name_conflict"]);
        Assert.Equal(1, report.Stats.WarningsByCode["file_changing"]);
        var finished = Assert.IsType<BackupRunCompleted>(Assert.Single(r.World.Events.Published));
        Assert.Equal(BackupRunFinalStatus.CompletedWithErrors, finished.Status);
        Assert.Equal("up-9", Assert.Single(r.World.IngestReads.Single()));
    }

    [Fact]
    public async Task An_upload_committed_in_Ingest_whose_event_was_lost_counts_as_uploaded()
    {
        var r = new Rig();
        await r.InitAsync();
        var lost = r.Add(EntryState.Uploading, "lost.bin", uploadId: "up-lost");
        var gone = r.Add(EntryState.Uploading, "gone.bin", uploadId: "up-gone");
        r.Committed("up-lost");

        var outcome = await r.CompleteAsync();

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(EntryState.Uploaded, lost.State);
        Assert.Equal(EntryState.NotUploaded, gone.State);
        Assert.Equal(1, outcome.Value!.Stats.Uploaded);
        Assert.Equal(10L, outcome.Value.Stats.UploadedBytes);
        Assert.Equal(1, outcome.Value.Stats.NotUploaded);
        Assert.Equal("completed_with_errors", outcome.Value.State);
        Assert.Equal(JobWorld.Now, r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task Completing_in_planning_is_plan_not_finished_and_changes_nothing()
    {
        var r = new Rig();
        await r.InitAsync(uploading: false);

        var outcome = await r.CompleteAsync();

        Assert.Equal("plan_not_finished", outcome.Code);
        Assert.Equal(RunState.Planning, r.Run.State);
        Assert.Empty(r.World.Events.Published);
        Assert.Empty(r.World.Audit.Records);
    }

    [Fact]
    public async Task Completing_twice_returns_the_same_report_and_publishes_and_audits_once()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Uploaded, "ok.txt");
        r.Add(EntryState.Failed, "bad.txt", EntryClassification.Link, "name_conflict");

        var first = await r.CompleteAsync();
        var second = await r.CompleteAsync(new ClientIssueInput("DCIM", "ignored", "client_unreadable"));

        Assert.True(first.IsOk && second.IsOk, second.Code);
        Assert.Equal(first.Value!.State, second.Value!.State);
        Assert.Equal(first.Value.Issues, second.Value.Issues);
        Assert.Equal(first.Value.Stats.ErrorsByCode, second.Value.Stats.ErrorsByCode);
        Assert.Single(r.World.Events.Published);
        Assert.Single(r.World.Audit.Records);
        Assert.Single(r.Plan.Issues);
    }

    [Fact]
    public async Task Another_Device_gets_run_not_found_and_an_access_denied_audit()
    {
        var r = new Rig();
        await r.InitAsync();
        var other = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), r.World.Owner, GlobalRole.User, null, null, SessionKind.Device);

        var outcome = await r.World.Complete(r.Plan).CompleteAsync(other, r.Run.Id.Value, [], null, default);

        Assert.Equal("run_not_found", outcome.Code);
        Assert.Equal(RunState.Uploading, r.Run.State);
        var audit = Assert.Single(r.World.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Empty(r.World.Events.Published);
    }

    [Fact]
    public async Task A_Run_where_every_entry_fails_completes_with_errors_and_does_not_mark_the_Job_successful()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Failed, "a", EntryClassification.Link, "name_conflict");
        r.Add(EntryState.Failed, "b", EntryClassification.Link, "name_conflict");

        var outcome = await r.CompleteAsync();

        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Null(r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task Issue_0125_a_Run_with_errors_but_a_confirmed_upload_clears_the_overdue_episode()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Job.MarkOverdue(JobWorld.Now.AddHours(-1));
        r.Add(EntryState.Uploaded, "ok.bin");
        r.Run.AddStat("uploaded", 1);
        r.Add(EntryState.Failed, "bad.bin", EntryClassification.Link, "name_conflict");

        var outcome = await r.CompleteAsync();

        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Null(r.Job.OverdueSince);
        Assert.Equal(JobWorld.Now, r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task Issue_0125_a_Run_with_errors_and_nothing_confirmed_keeps_the_overdue_episode()
    {
        var r = new Rig();
        await r.InitAsync();
        var since = JobWorld.Now.AddHours(-1);
        r.Job.MarkOverdue(since);
        r.Add(EntryState.Failed, "a", EntryClassification.Link, "name_conflict");

        var outcome = await r.CompleteAsync();

        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Equal(since, r.Job.OverdueSince);
        Assert.Null(r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task All_unchanged_but_a_denied_deletion_completes_with_errors_and_does_not_mark_the_Job_successful()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Unchanged, "a", EntryClassification.Unchanged);
        r.Add(EntryState.Failed, "gone", EntryClassification.Upload, "denied", kind: EntryKind.Deletion);

        var outcome = await r.CompleteAsync();

        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Null(r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task Unchanged_files_and_a_skipped_one_complete_with_errors_and_do_not_mark_the_Job_successful()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Unchanged, "a", EntryClassification.Unchanged);
        r.Add(EntryState.Unchanged, "b", EntryClassification.Unchanged);
        r.Add(EntryState.Skipped, "c", EntryClassification.Upload, "file_changing");

        var outcome = await r.CompleteAsync();

        Assert.Equal("completed_with_errors", outcome.Value!.State);
        Assert.Null(r.Job.LastSuccessfulRunAt);
    }

    [Fact]
    public async Task The_issue_list_is_capped_but_the_counters_count_every_failure_and_the_report_is_truncated()
    {
        var r = new Rig();
        await r.InitAsync();
        for (var i = 0; i < 1500; i++) r.Add(EntryState.Failed, "f" + i, EntryClassification.Link, "name_conflict");

        var outcome = await r.CompleteAsync();

        var report = outcome.Value!;
        Assert.Equal(1000, report.Issues.Count);
        Assert.Equal(1000, r.Plan.Issues.Count);
        Assert.Equal(1500, report.Stats.ErrorsByCode["name_conflict"]);
        Assert.True(report.Truncated);
    }

    [Fact]
    public async Task Client_issues_share_the_limit_and_must_be_client_codes()
    {
        var r = new Rig();
        await r.InitAsync();

        Assert.Equal("invalid_request", (await r.CompleteAsync(new ClientIssueInput("DCIM", "x", "name_conflict"))).Code);
        Assert.Equal(RunState.Uploading, r.Run.State);

        var many = Enumerable.Range(0, 1001).Select(i => new ClientIssueInput("DCIM", "p" + i, "client_unreadable")).ToArray();
        Assert.Equal("invalid_request", (await r.CompleteAsync(many)).Code);
        Assert.Empty(r.World.Events.Published);
    }

    [Fact]
    public async Task A_symlink_warning_from_the_client_does_not_force_completed_with_errors()
    {
        var r = new Rig();
        await r.InitAsync();
        r.Add(EntryState.Linked, "a", EntryClassification.Link);

        var outcome = await r.CompleteAsync(new ClientIssueInput("DCIM", "ln", "client_symlink_skipped"));

        Assert.Equal("completed", outcome.Value!.State);
        var issue = Assert.Single(outcome.Value.Issues);
        Assert.Equal("warning", issue.Severity);
        Assert.Equal(1, outcome.Value.Stats.WarningsByCode["client_symlink_skipped"]);
    }
}
