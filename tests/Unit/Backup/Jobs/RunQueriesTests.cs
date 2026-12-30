using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0127: the PWA reads of Runs, incidents and Device status, and who may cancel what.</summary>
public sealed class RunQueriesTests
{
    private static CurrentPrincipal Admin(Guid? id = null) =>
        new(PrincipalType.User, id ?? Guid.NewGuid(), id ?? Guid.NewGuid(), GlobalRole.Admin, null, Guid.NewGuid(), SessionKind.Pwa);

    private static CurrentPrincipal Superadmin() =>
        new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

    private static CurrentPrincipal Token(JobWorld w) =>
        new(PrincipalType.User, w.Owner, w.Owner, GlobalRole.User, null, Guid.NewGuid(), SessionKind.OAuthClient);

    private static CurrentPrincipal Stranger() =>
        new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private static BackupRun AddRun(JobWorld w, BackupJob job, DateTimeOffset at, bool finished = false)
    {
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, at);
        if (finished)
        {
            run.BeginClosing(at.AddSeconds(10));
            run.BeginLinking(Guid.NewGuid(), 100, at.AddSeconds(20));
            run.ActivateUploads(at.AddSeconds(30));
            run.Complete(false, at.AddMinutes(1));
        }
        w.Runs.Stored.Add(run);
        return run;
    }

    private static (string Action, AuditOutcome Outcome)[] Actions(JobWorld w) => [.. w.Audit.Records.Select(r => (r.Action, r.Outcome))];

    // --- ListRuns ---

    [Fact]
    public async Task ListRuns_pages_the_history_newest_first_with_a_cursor_and_the_stats_of_each_Run()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var oldest = AddRun(w, job, JobWorld.Now.AddHours(-3), finished: true);
        var middle = AddRun(w, job, JobWorld.Now.AddHours(-2), finished: true);
        middle.SetStat("uploaded", 4);
        var newest = AddRun(w, job, JobWorld.Now.AddHours(-1), finished: true);

        var first = await w.Query().ListRunsAsync(w.Pwa, job.Id.Value, null, 2, null, default);
        Assert.True(first.IsOk, first.Code);
        Assert.Equal([newest.Id.Value, middle.Id.Value], first.Value!.Items.Select(i => i.Id));
        Assert.Equal(4, first.Value.Items[1].Stats.Uploaded);
        Assert.NotNull(first.Value.NextCursor);

        var second = await w.Query().ListRunsAsync(w.Pwa, job.Id.Value, first.Value.NextCursor, 2, null, default);
        Assert.True(second.IsOk, second.Code);
        Assert.Equal([oldest.Id.Value], second.Value!.Items.Select(i => i.Id));
        Assert.Null(second.Value.NextCursor);
        Assert.Empty(w.Audit.Records);
    }

    [Fact]
    public async Task ListRuns_with_a_malformed_cursor_is_invalid_cursor()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        AddRun(w, job, JobWorld.Now.AddHours(-1));

        var outcome = await w.Query().ListRunsAsync(w.Pwa, job.Id.Value, "not-a-cursor", null, null, default);

        Assert.Equal("invalid_cursor", outcome.Code);
    }

    [Fact]
    public async Task ListRuns_of_a_foreign_Job_is_job_not_found_and_audited_but_a_managing_admin_reads_it()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        AddRun(w, job, JobWorld.Now.AddHours(-1));
        w.Scope.Restrict(w.Owner);

        var denied = await w.Query().ListRunsAsync(Stranger(), job.Id.Value, null, null, "10.0.0.9", default);
        Assert.Equal("job_not_found", denied.Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);

        var managed = await w.Query().ListRunsAsync(Admin(), job.Id.Value, null, null, null, default);
        Assert.True(managed.IsOk, managed.Code);
        Assert.Single(managed.Value!.Items);
        Assert.Equal([w.Owner], w.Scope.Asked.Distinct());
    }

    [Fact]
    public async Task ListRuns_of_an_admin_that_does_not_manage_the_owner_is_job_not_found_and_audited()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        w.Scope.Restrict(Guid.NewGuid());

        var outcome = await w.Query().ListRunsAsync(Admin(), job.Id.Value, null, null, null, default);

        Assert.Equal("job_not_found", outcome.Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
    }

    // --- Run and incidents ---

    [Fact]
    public async Task GetDetail_returns_the_stats_to_the_owner_the_managing_admin_and_the_superadmin_but_not_to_an_admin_that_does_not_manage()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1), finished: true);
        run.SetStat("linked", 7);
        w.Scope.Restrict(w.Owner);

        var owner = await w.Get().GetDetailAsync(w.Pwa, run.Id.Value, null, default);
        var admin = await w.Get().GetDetailAsync(Admin(), run.Id.Value, null, default);
        var root = await w.Get().GetDetailAsync(Superadmin(), run.Id.Value, null, default);
        Assert.True(owner.IsOk, owner.Code);
        Assert.Equal(7, owner.Value!.Stats.Linked);
        Assert.Equal(run.Id.Value, owner.Value.Run.Id);
        Assert.True(admin.IsOk, admin.Code);
        Assert.True(root.IsOk, root.Code);
        Assert.Empty(w.Audit.Records);

        w.Scope.Restrict(Guid.NewGuid());
        var other = await w.Get().GetDetailAsync(Admin(), run.Id.Value, "10.0.0.2", default);
        Assert.Equal("run_not_found", other.Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
    }

    [Fact]
    public async Task GetIssues_lists_the_stored_incidents_without_paths_of_the_client_and_flags_the_truncation()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1), finished: true);
        await w.Plan.AddIssuesAsync(run.Id,
        [
            new RunIssue { RunId = run.Id, Seq = 1, SourceName = "DCIM", RelativePath = "a/b.jpg", Code = "client_read_error", Severity = IssueSeverity.Error },
            new RunIssue { RunId = run.Id, Seq = 2, SourceName = "DCIM", RelativePath = "c.jpg", Code = "client_symlink_skipped", Severity = IssueSeverity.Warning },
        ], 1000, default);

        var outcome = await w.Query().GetIssuesAsync(w.Pwa, run.Id.Value, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(2, outcome.Value!.Items.Count);
        Assert.Equal(new RunIssueDetail("DCIM", "a/b.jpg", "client_read_error", "error"), outcome.Value.Items[0]);
        Assert.Equal("warning", outcome.Value.Items[1].Severity);
        Assert.False(outcome.Value.Truncated);

        run.SetStat("errorsByCode", new Dictionary<string, long> { ["client_read_error"] = 1500 });
        var truncated = await w.Query().GetIssuesAsync(w.Pwa, run.Id.Value, null, default);
        Assert.True(truncated.Value!.Truncated);
    }

    [Fact]
    public async Task GetIssues_is_not_found_for_a_foreign_user_audited_and_an_ApiKey_needs_an_interactive_Session()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1));

        Assert.Equal("run_not_found", (await w.Query().GetIssuesAsync(Stranger(), run.Id.Value, null, default)).Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
        var apiKey = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), w.Owner, GlobalRole.User, null, null, null) { TokenKind = TokenCredentialKind.ApiKey };
        Assert.Equal("interactive_session_required", (await w.Query().GetIssuesAsync(apiKey, run.Id.Value, null, default)).Code);
    }

    // --- Device status ---

    [Fact]
    public async Task DeviceStatus_gives_the_last_contact_the_protocol_and_each_Job_with_its_last_Run_and_delay()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1), finished: true);
        w.States.Stored[w.DeviceId] = new DeviceBackupState { DeviceId = new DeviceId(w.DeviceId), UserId = new DeviceCloud.Backup.Domain.UserId(w.Owner), LastContactAt = JobWorld.Now.AddMinutes(-3), LastProtocolVersion = 1 };

        var outcome = await w.Query().GetDeviceStatusAsync(w.Pwa, w.DeviceId, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(JobWorld.Now.AddMinutes(-3), outcome.Value!.LastContactAt);
        Assert.Equal(1, outcome.Value.ProtocolVersion);
        var item = Assert.Single(outcome.Value.Jobs);
        Assert.Equal(job.Id.Value, item.Id);
        Assert.Equal("Fotos", item.Name);
        Assert.Equal(run.Id.Value, item.LastRun!.RunId);
    }

    [Fact]
    public async Task DeviceStatus_of_a_Device_that_never_connected_has_no_contact_and_a_foreign_one_is_device_not_found_and_audited()
    {
        var w = new JobWorld();
        await w.StoredJobAsync();

        var fresh = await w.Query().GetDeviceStatusAsync(w.Pwa, w.DeviceId, null, default);
        Assert.True(fresh.IsOk, fresh.Code);
        Assert.Null(fresh.Value!.LastContactAt);
        Assert.Null(fresh.Value.ProtocolVersion);

        w.Scope.Restrict(Guid.NewGuid());
        var foreign = await w.Query().GetDeviceStatusAsync(Stranger(), w.DeviceId, null, default);
        Assert.Equal("device_not_found", foreign.Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
    }

    // --- Jobs of other users ---

    [Fact]
    public async Task ListJobs_of_a_managed_user_works_and_of_an_unmanaged_one_is_user_not_manageable_and_audited()
    {
        var w = new JobWorld();
        await w.StoredJobAsync();
        w.Scope.Restrict(w.Owner);
        var admin = Admin();

        var managed = await w.QueryJobs().ListAsync(admin, null, w.Owner, null, default);
        Assert.True(managed.IsOk, managed.Code);
        Assert.Single(managed.Value!);

        w.Scope.Restrict(Guid.NewGuid());
        var denied = await w.QueryJobs().ListAsync(admin, null, w.Owner, "10.0.0.3", default);
        Assert.Equal("user_not_manageable", denied.Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));

        var own = await w.QueryJobs().ListAsync(w.Pwa, null, w.Owner, null, default);
        Assert.True(own.IsOk, own.Code);
    }

    [Fact]
    public async Task GetJob_for_a_managing_admin_hides_the_client_paths_and_the_owner_keeps_them()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        w.Scope.Restrict(w.Owner);

        var admin = await w.QueryJobs().GetAsync(Admin(), job.Id.Value, null, default);
        Assert.True(admin.IsOk, admin.Code);
        Assert.True(admin.Value!.ClientPathsHidden);
        Assert.All(admin.Value.Sources, s => Assert.Equal("", s.ClientPath));

        var owner = await w.QueryJobs().GetAsync(w.Pwa, job.Id.Value, null, default);
        Assert.False(owner.Value!.ClientPathsHidden);
        Assert.Equal("/storage/emulated/0/DCIM", owner.Value.Sources[0].ClientPath);

        w.Scope.Restrict(Guid.NewGuid());
        var other = await w.QueryJobs().GetAsync(Admin(), job.Id.Value, null, default);
        Assert.Equal("job_not_found", other.Code);
    }

    // --- CancelRun ---

    [Fact]
    public async Task Cancel_by_a_managing_admin_is_run_not_manageable_audited_and_the_Run_stays_active()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1));
        w.Scope.Restrict(w.Owner);

        var outcome = await w.Cancel().CancelAsync(Admin(), run.Id.Value, false, "10.0.0.4", default);

        Assert.Equal("run_not_manageable", outcome.Code);
        Assert.True(run.IsActive);
        Assert.Empty(w.Released);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
        Assert.Equal("run_not_manageable", w.Audit.Records[0].Details!["reason"]);
    }

    [Fact]
    public async Task Cancel_by_the_superadmin_on_a_foreign_Device_ends_it_as_cancelled_by_superadmin_releases_the_reservation_and_audits_both()
    {
        var w = new JobWorld { ReleasedBytes = 5L * 1024 * 1024 * 1024 };
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1));
        var root = Superadmin();

        var outcome = await w.Cancel().CancelAsync(root, run.Id.Value, false, "10.0.0.5", default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(RunState.Cancelled, run.State);
        Assert.Equal("cancelled_by_superadmin", run.EndReason);
        Assert.Equal([(RunTerminator.HolderKind, run.Id.Value, "Completed")], w.Released);
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal(BackupEventSeverity.Warning, failed.Severity);
        Assert.Equal([BackupAuditActions.RunFinished, BackupAuditActions.RunCancelledBySuperadmin], w.Audit.Records.Select(r => r.Action));
        var extra = w.Audit.Records[1];
        Assert.Equal(AuditOutcome.Succeeded, extra.Outcome);
        Assert.Equal(w.Owner, extra.TargetId);
        Assert.Equal(run.DeviceRootNodeId.Value, extra.NodeId);
        Assert.Equal(root.UserId, extra.Principal.Id);
        Assert.Equal((5L * 1024 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture), extra.Details!["reservedBytes"]);
        Assert.Equal(w.DeviceId.ToString(), extra.Details["deviceId"]);
    }

    [Fact]
    public async Task Cancel_by_the_superadmin_on_his_own_Device_is_a_normal_cancel_without_the_extra_audit()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1));
        var self = new CurrentPrincipal(PrincipalType.User, w.Owner, w.Owner, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

        var outcome = await w.Cancel().CancelAsync(self, run.Id.Value, false, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal("user_stopped", run.EndReason);
        Assert.Equal([BackupAuditActions.RunFinished], w.Audit.Records.Select(r => r.Action));
    }

    [Fact]
    public async Task Cancel_of_an_already_finished_Run_by_the_superadmin_is_run_not_active_without_the_extra_audit()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1), finished: true);

        var outcome = await w.Cancel().CancelAsync(Superadmin(), run.Id.Value, false, null, default);

        Assert.Equal("run_not_active", outcome.Code);
        Assert.DoesNotContain(w.Audit.Records, r => r.Action == BackupAuditActions.RunCancelledBySuperadmin);
    }

    [Fact]
    public async Task Cancel_with_a_Token_is_interactive_session_required_before_looking_up_the_Run_and_a_stranger_gets_run_not_found()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job, JobWorld.Now.AddHours(-1));

        Assert.Equal("interactive_session_required", (await w.Cancel().CancelAsync(Token(w), Guid.NewGuid(), false, null, default)).Code);
        Assert.Equal("interactive_session_required", (await w.Cancel().CancelAsync(Token(w), run.Id.Value, false, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Cancel().CancelAsync(Stranger(), run.Id.Value, false, null, default)).Code);
        Assert.True(run.IsActive);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], Actions(w));
    }

    // --- IBackupQueries ---

    [Fact]
    public async Task IBackupQueries_gives_the_Jobs_with_their_last_Run_and_the_active_Run_ids_of_a_Device()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        AddRun(w, job, JobWorld.Now.AddHours(-2), finished: true);
        var active = AddRun(w, job, JobWorld.Now.AddHours(-1));
        IBackupQueries queries = new BackupQueries(w.Jobs, w.Runs, w.States, null!, null!, w.Releases);

        var summary = await queries.GetDeviceSummaryAsync(w.DeviceId, default);

        Assert.Equal(job.Id.Value, Assert.Single(summary!.Jobs).JobId);
        Assert.Equal(active.Id.Value, summary.Jobs[0].LastRun!.RunId);
        Assert.Equal([active.Id.Value], await queries.ListActiveRunIdsAsync(w.DeviceId, default));
        Assert.Null(await queries.GetDeviceSummaryAsync(Guid.NewGuid(), default));
    }
}
