using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

public sealed class RunUseCaseTests
{
    private static OpenRunCommand Manual(BackupJob job) => new(job.Id.Value, "manual");

    private static BackupRun Active(JobWorld w, BackupJob job, DateTimeOffset? at = null)
    {
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, at ?? JobWorld.Now.AddMinutes(-5));
        w.Runs.Stored.Add(run);
        return run;
    }

    private static CurrentPrincipal Oauth(JobWorld w) => new(PrincipalType.User, w.Owner, w.Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.OAuthClient);

    [Fact]
    public async Task Open_creates_a_Run_in_planning_open_takes_the_device_lock_and_audits_started()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), "10.0.0.1", default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(outcome.Value!.Created);
        Assert.False(outcome.Value.Resumed);
        Assert.Equal("planning", outcome.Value.State);
        Assert.Equal("open", outcome.Value.PlanPhase);
        Assert.Single(w.Runs.Stored);
        Assert.Equal([w.DeviceId], w.Lock.Taken.Select(d => d.Value));
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.RunStarted, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(w.Runs.Stored[0].Id.Value, record.TargetId);
    }

    [Fact]
    public async Task Open_with_an_active_Run_resumes_it_without_auditing_and_without_counting_it()
    {
        var w = new JobWorld { Settings = Snapshot.Settings(maxRuns: 1) };
        var job = await w.StoredJobAsync();
        var active = Active(w, job);

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(outcome.Value!.Resumed);
        Assert.False(outcome.Value.Created);
        Assert.Equal(active.Id.Value, outcome.Value.Id);
        Assert.Single(w.Runs.Stored);
        Assert.Empty(w.Audit.Records);
    }

    [Fact]
    public async Task A_resumed_Run_says_how_many_batches_and_entries_it_already_got()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var active = Active(w, job);
        foreach (var entries in new[] { 2, 1 })
        {
            w.Plan.Batches.Add(new BackupRunBatch
            {
                RunId = active.Id, BatchId = BatchId.New(), RequestHash = new string('0', 64), EntryCount = entries, DeletionCount = 0,
                ReceivedAt = JobWorld.Now, Response = "{}",
            });
        }

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.Equal((2, 3), (outcome.Value!.AcceptedBatches, outcome.Value.AcceptedEntries));
    }

    [Fact]
    public async Task Open_loses_the_race_when_the_index_rejects_it_and_returns_the_other_Run_as_resumed()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var other = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Manual, 1, JobWorld.Now);
        w.Runs.OnTryAdd = () => w.Runs.Stored.Add(other);

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(outcome.Value!.Resumed);
        Assert.Equal(other.Id.Value, outcome.Value.Id);
        Assert.Single(w.Runs.Stored);
        Assert.Empty(w.Audit.Records);
    }

    [Fact]
    public async Task Open_counts_a_sliding_24_hour_window_the_tenth_passes_and_the_eleventh_is_run_limit_exceeded()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        w.Runs.ExtraStarted = 9;

        var tenth = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);
        Assert.True(tenth.IsOk, tenth.Code);
        Assert.Equal(JobWorld.Now.AddHours(-24), w.Runs.LastSince);
        w.Runs.Stored.Clear();
        w.Runs.ExtraStarted = 10;

        var eleventh = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.Equal("run_limit_exceeded", eleventh.Code);
        Assert.Empty(w.Runs.Stored);
    }

    [Fact]
    public async Task Open_refuses_a_disabled_Job_a_foreign_Job_and_an_unavailable_target()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var foreign = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(Guid.NewGuid()), new UserId(w.Owner), "X", "X", new SpaceId(w.Space),
            new NodeId(w.Target), new NodeId(w.CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/a")], true, new UserId(w.Owner), JobWorld.Now));
        w.Jobs.Stored.Add(foreign);

        Assert.Equal("job_not_found", (await w.Open().OpenAsync(w.DevicePrincipal, new OpenRunCommand(Guid.NewGuid(), "manual"), null, default)).Code);
        Assert.Empty(w.Audit.Records);
        Assert.Equal("job_not_found", (await w.Open().OpenAsync(w.DevicePrincipal, Manual(foreign), null, default)).Code);
        var denied = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, denied.Action);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);

        w.RootState = StorageNodeState.Trashed;
        Assert.Equal("job_target_unavailable", (await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default)).Code);
        w.RootState = null;
        Assert.Equal("job_target_unavailable", (await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default)).Code);
        w.RootState = StorageNodeState.Active;

        job.Disable(new UserId(w.Owner), JobWorld.Now);
        Assert.Equal("job_disabled", (await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default)).Code);
        Assert.Empty(w.Runs.Stored);
    }

    [Fact]
    public async Task Open_without_backup_manage_for_the_Device_is_job_not_authorized_and_audited_as_denied()
    {
        var w = new JobWorld
        {
            Rule = (p, action, _) => p.Type == PrincipalType.Device && action == NodeActions.BackupManage
                ? new AuthorizationDecision.Denied(DenialReason.NotPermitted) : new AuthorizationDecision.Allowed(false),
        };
        var job = await w.StoredJobAsync();

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.Equal("job_not_authorized", outcome.Code);
        Assert.Contains(w.Authorized, a => a.Action == NodeActions.BackupManage && a.Node == w.CreatedRoot && a.Principal.Type == PrincipalType.Device);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Empty(w.Runs.Stored);
    }

    [Fact]
    public async Task Open_consumes_the_run_request_for_a_manual_trigger_and_for_a_requested_Job_but_not_for_a_plain_scheduled_one()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();

        var scheduled = await w.Open().OpenAsync(w.DevicePrincipal, new OpenRunCommand(job.Id.Value, "scheduled"), null, default);
        Assert.True(scheduled.IsOk, scheduled.Code);
        Assert.Equal(0, w.Jobs.Updated);

        w.Runs.Stored.Clear();
        job.RequestRun(new UserId(w.Owner), JobWorld.Now);
        var requested = await w.Open().OpenAsync(w.DevicePrincipal, new OpenRunCommand(job.Id.Value, "scheduled"), null, default);
        Assert.True(requested.IsOk, requested.Code);
        Assert.Null(job.RunRequestedAt);
        Assert.Equal(1, w.Jobs.Updated);

        w.Runs.Stored.Clear();
        var manual = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);
        Assert.True(manual.IsOk, manual.Code);
        Assert.Equal(2, w.Jobs.Updated);
    }

    [Fact]
    public async Task Open_ends_a_Run_that_started_before_the_relink_as_device_relink_required_and_creates_a_new_one()
    {
        var w = new JobWorld { RelinkedAt = JobWorld.Now.AddMinutes(-1) };
        var job = await w.StoredJobAsync();
        var old = Active(w, job, JobWorld.Now.AddMinutes(-30));

        var outcome = await w.Open().OpenAsync(w.DevicePrincipal, Manual(job), null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(outcome.Value!.Created);
        Assert.NotEqual(old.Id.Value, outcome.Value.Id);
        Assert.Equal(RunState.Failed, old.State);
        Assert.Equal(EndReasons.DeviceRelinkRequired, old.EndReason);
        Assert.Contains(w.Events.Published, e => e is BackupRunFailed f && f.RunId == old.Id.Value && f.State == BackupRunFailureState.Failed);
    }

    [Fact]
    public async Task Get_allows_the_Device_and_the_owner_in_the_PWA_and_hides_the_Run_from_anyone_else()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);

        var byDevice = await w.Get().GetAsync(w.DevicePrincipal, run.Id.Value, null, default);
        var byOwner = await w.Get().GetAsync(w.Pwa, run.Id.Value, null, default);
        Assert.True(byDevice.IsOk, byDevice.Code);
        Assert.True(byOwner.IsOk, byOwner.Code);
        Assert.Equal("planning", byOwner.Value!.State);
        Assert.Empty(w.Audit.Records);

        var otherDevice = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), w.Owner, GlobalRole.User, null, null, SessionKind.Device);
        var stranger = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        Assert.Equal("run_not_found", (await w.Get().GetAsync(otherDevice, run.Id.Value, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Get().GetAsync(stranger, run.Id.Value, null, default)).Code);
        Assert.Equal(2, w.Audit.Records.Count(r => r.Action == BackupAuditActions.AccessDenied && r.Outcome == AuditOutcome.Denied));
        Assert.Equal("run_not_found", (await w.Get().GetAsync(w.DevicePrincipal, Guid.NewGuid(), null, default)).Code);
        Assert.Equal("interactive_session_required", (await w.Get().GetAsync(Oauth(w), run.Id.Value, null, default)).Code);
    }

    [Fact]
    public async Task Cancel_by_the_Device_is_idempotent_and_maps_failed_to_agent_reported_failure_and_not_failed_to_user_stopped()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);

        var stopped = await w.Cancel().CancelAsync(w.DevicePrincipal, run.Id.Value, false, null, default);
        Assert.True(stopped.IsOk, stopped.Code);
        Assert.Equal(RunState.Cancelled, run.State);
        Assert.Equal(EndReasons.UserStopped, run.EndReason);
        var again = await w.Cancel().CancelAsync(w.DevicePrincipal, run.Id.Value, true, null, default);
        Assert.True(again.IsOk, again.Code);
        Assert.Equal(RunState.Cancelled, run.State);
        Assert.Single(w.Events.Published);

        var second = Active(w, job);
        var failed = await w.Cancel().CancelAsync(w.DevicePrincipal, second.Id.Value, true, null, default);
        Assert.True(failed.IsOk, failed.Code);
        Assert.Equal(RunState.Failed, second.State);
        Assert.Equal(EndReasons.AgentReportedFailure, second.EndReason);
    }

    [Fact]
    public async Task Cancel_by_the_owner_in_the_PWA_cancels_and_a_terminal_Run_is_run_not_active()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);

        var first = await w.Cancel().CancelAsync(w.Pwa, run.Id.Value, false, null, default);
        Assert.True(first.IsOk, first.Code);
        Assert.Equal(EndReasons.UserStopped, run.EndReason);
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal(BackupEventSeverity.Warning, failed.Severity);
        var finished = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.RunFinished, finished.Action);
        Assert.Equal(AuditOutcome.Succeeded, finished.Outcome);

        Assert.Equal("run_not_active", (await w.Cancel().CancelAsync(w.Pwa, run.Id.Value, false, null, default)).Code);
    }

    [Fact]
    public async Task Cancel_by_another_owner_or_Device_is_run_not_found_and_audited_and_a_token_is_not_interactive()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);
        var otherDevice = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), w.Owner, GlobalRole.User, null, null, SessionKind.Device);
        var stranger = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

        Assert.Equal("run_not_found", (await w.Cancel().CancelAsync(otherDevice, run.Id.Value, false, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Cancel().CancelAsync(stranger, run.Id.Value, false, null, default)).Code);
        Assert.Equal("interactive_session_required", (await w.Cancel().CancelAsync(Oauth(w), run.Id.Value, false, null, default)).Code);

        Assert.True(run.IsActive);
        Assert.Equal(2, w.Audit.Records.Count(r => r.Action == BackupAuditActions.AccessDenied && r.Outcome == AuditOutcome.Denied));
        Assert.Empty(w.Events.Published);
    }

    [Fact]
    public async Task Terminate_twice_publishes_one_event_and_one_audit_and_releases_the_reservation_and_the_uploads_by_holder()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);
        run.BeginClosing(JobWorld.Now);
        var terminator = w.Terminator();

        var first = await terminator.TerminateAsync(run.Id.Value, EndReasons.QuotaExceeded, AuditPrincipal.System, null, default);
        var second = await terminator.TerminateAsync(run.Id.Value, EndReasons.QuotaExceeded, AuditPrincipal.System, null, default);

        Assert.True(first);
        Assert.False(second);
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal(BackupRunFailureState.Failed, failed.State);
        Assert.Equal(BackupEventSeverity.Error, failed.Severity);
        Assert.Equal(EndReasons.QuotaExceeded, failed.EndReason);
        Assert.Equal(job.OwnerUserId.Value, failed.UserId);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.RunFinished, record.Action);
        Assert.Equal(job.DeviceRootNodeId.Value, record.NodeId);
        Assert.Equal(run.Id.Value, record.TargetId);
        Assert.Equal([(run.Id.Value, EndReasons.QuotaExceeded)], w.CancelledUploads);
        Assert.Equal([("BackupRun", run.Id.Value, "Completed")], w.Released);
        Assert.Equal(JobWorld.Now, run.CleanupCompletedAt);
    }

    [Fact]
    public async Task A_failure_after_the_commit_leaves_the_cleanup_pending_and_a_repeat_finishes_it_without_a_second_event()
    {
        var w = new JobWorld { UploadsFailure = new InvalidOperationException("ingest down") };
        var job = await w.StoredJobAsync();
        var run = Active(w, job);
        var terminator = w.Terminator();

        var first = await terminator.TerminateAsync(run.Id.Value, EndReasons.MaxDuration, AuditPrincipal.System, null, default);

        Assert.True(first);
        Assert.Equal(RunState.Abandoned, run.State);
        Assert.Null(run.CleanupCompletedAt);

        w.UploadsFailure = null;
        var second = await terminator.TerminateAsync(run.Id.Value, EndReasons.MaxDuration, AuditPrincipal.System, null, default);

        Assert.False(second);
        Assert.NotNull(run.CleanupCompletedAt);
        Assert.Equal(2, w.CancelledUploads.Count);
        Assert.Equal(BackupEventSeverity.Warning, Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published)).Severity);
        Assert.Single(w.Audit.Records);
    }

    [Fact]
    public async Task Deleting_the_Job_cancels_its_active_Run_with_job_deleted()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = Active(w, job);

        var outcome = await w.Manage().DeleteAsync(w.Pwa, job.Id.Value, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(job.IsDeleted);
        Assert.Equal(RunState.Cancelled, run.State);
        Assert.Equal(EndReasons.JobDeleted, run.EndReason);
        Assert.Contains(w.Events.Published, e => e is BackupRunFailed f && f.EndReason == EndReasons.JobDeleted && f.State == BackupRunFailureState.Cancelled);
        Assert.Contains(w.Audit.Records, r => r.Action == BackupAuditActions.RunFinished);
    }
}
