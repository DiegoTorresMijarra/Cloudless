using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Protocol;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

public sealed class JobUseCaseTests
{
    private static AuthorizationDecision Deny(DenialReason reason = DenialReason.NotPermitted) => new AuthorizationDecision.Denied(reason);

    [Fact]
    public async Task Create_reuses_the_existing_DeviceRoot_checks_backup_manage_and_write_and_audits_without_the_client_path()
    {
        var w = new JobWorld { ExistingRoot = Guid.NewGuid() };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), "10.0.0.1", default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(outcome.Value!.DeviceRootReused);
        Assert.Equal(1, outcome.Value.Revision);
        Assert.Equal(w.ExistingRoot, outcome.Value.DeviceRootNodeId);
        Assert.Equal("Familia/Móvil", outcome.Value.DeviceRootPath);
        Assert.Contains(w.Authorized, a => a.Action == NodeActions.BackupManage && a.Node == w.Target && a.Principal.SessionKind == SessionKind.Pwa);
        Assert.Contains(w.Authorized, a => a.Action == NodeActions.Write && a.Node == w.Target && a.Principal.SessionKind == SessionKind.Pwa);
        Assert.Equal([w.DeviceId], w.Lock.Taken.Select(d => d.Value));
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.JobCreated, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal("1", record.Details["revision"]);
        Assert.DoesNotContain(record.Details, d => d.Key.Contains("clientPath", StringComparison.OrdinalIgnoreCase) || d.Value.Contains("/storage/"));
    }

    [Fact]
    public async Task Create_without_write_on_the_folder_is_denied_before_touching_the_DeviceRoot()
    {
        var w = new JobWorld { Rule = (_, action, _) => action == NodeActions.Write ? Deny() : new AuthorizationDecision.Allowed(false) };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("node_action_denied", outcome.Code);
        Assert.Equal(0, w.EnsureCalls);
        Assert.Equal(0, w.Jobs.Added);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
    }

    [Fact]
    public async Task Create_on_a_missing_folder_is_node_not_found()
    {
        var w = new JobWorld { Rule = (_, _, _) => Deny(DenialReason.NodeNotFound) };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("node_not_found", outcome.Code);
        Assert.Equal(0, w.Jobs.Added);
    }

    [Fact]
    public async Task Create_for_a_Device_of_another_user_is_device_not_found_and_audited()
    {
        var w = new JobWorld { DeviceOwner = Guid.NewGuid() };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("device_not_found", outcome.Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(0, w.EnsureCalls);
    }

    [Fact]
    public async Task Create_for_a_revoked_Device_is_device_not_active()
    {
        var w = new JobWorld { DeviceStatus = IdentityDeviceStatus.Revoked };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("device_not_active", outcome.Code);
        Assert.Equal(0, w.Jobs.Added);
    }

    [Fact]
    public async Task Create_is_denied_when_the_Device_itself_cannot_write_in_the_DeviceRoot()
    {
        var w = new JobWorld { Rule = (p, _, _) => p.Type == PrincipalType.Device ? Deny() : new AuthorizationDecision.Allowed(false) };

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("node_action_denied", outcome.Code);
        Assert.Equal(0, w.Jobs.Added);
    }

    [Fact]
    public async Task Create_without_a_DeviceRoot_checks_the_folder_as_a_non_interactive_session_limited_to_that_folder()
    {
        var w = new JobWorld();

        await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        var checks = w.Authorized.Where(a => a.Principal.SessionKind == SessionKind.OAuthClient).ToList();
        Assert.Equal([NodeActions.BackupManage, NodeActions.Write], checks.Select(a => a.Action));
        Assert.All(checks, a =>
        {
            Assert.NotNull(a.Principal.Scope);
            Assert.Equal([w.Target], a.Principal.Scope.ScopeNodeIds);
            Assert.Equal([NodeActions.BackupManage, NodeActions.Write], a.Principal.Scope.ScopeActions);
        });
    }

    [Fact]
    public async Task Create_over_the_limit_is_job_limit_reached()
    {
        var w = new JobWorld { Settings = Snapshot.Settings(maxJobs: 1) };
        await w.StoredJobAsync("Otro");

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command(), null, default);

        Assert.Equal("job_limit_reached", outcome.Code);
        Assert.Equal(0, w.Jobs.Added);
    }

    [Fact]
    public async Task Create_with_a_repeated_name_is_job_name_taken()
    {
        var w = new JobWorld();
        await w.StoredJobAsync("Fotos");

        var outcome = await w.Create().ExecuteAsync(w.Pwa, w.Command("fotos", "Musica"), null, default);

        Assert.Equal("job_name_taken", outcome.Code);
    }

    [Fact]
    public async Task Create_with_an_invalid_cron_is_invalid_schedule_and_without_sources_is_invalid_name()
    {
        var w = new JobWorld();
        var cron = w.Command() with { Definition = w.Command().Definition with { Schedule = new ScheduleInput("cron", null, "*/5 * * * *", "Europe/Madrid") } };
        var empty = w.Command() with { Definition = w.Command().Definition with { Sources = [] } };

        Assert.Equal("invalid_schedule", (await w.Create().ExecuteAsync(w.Pwa, cron, null, default)).Code);
        Assert.Equal("invalid_name", (await w.Create().ExecuteAsync(w.Pwa, empty, null, default)).Code);
        Assert.Equal(0, w.Jobs.Added);
    }

    [Fact]
    public async Task Update_without_expected_revision_is_revision_required_and_with_a_stale_one_revision_mismatch()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var update = new UpdateJob(w.Support(), w.Jobs, new InlineUnitOfWork(), w.Lock);

        var missing = await update.ExecuteAsync(w.Pwa, job.Id.Value, null, w.Command("Nuevo").Definition, null, default);
        var stale = await update.ExecuteAsync(w.Pwa, job.Id.Value, 7, w.Command("Nuevo").Definition, null, default);

        Assert.Equal("revision_required", missing.Code);
        Assert.Equal("revision_mismatch", stale.Code);
        Assert.Equal(1, job.Revision);
    }

    [Fact]
    public async Task Update_for_a_revoked_Device_is_device_not_active_while_disabling_the_Job_still_works()
    {
        var w = new JobWorld { DeviceStatus = IdentityDeviceStatus.Revoked };
        var job = await w.StoredJobAsync();
        var update = new UpdateJob(w.Support(), w.Jobs, new InlineUnitOfWork(), w.Lock);

        var outcome = await update.ExecuteAsync(w.Pwa, job.Id.Value, 1, w.Command("Nuevo").Definition, null, default);
        Assert.Equal("device_not_active", outcome.Code);
        Assert.Equal("Fotos", job.Name);
        Assert.Equal(1, job.Revision);

        var disabled = await w.Manage().SetEnabledAsync(w.Pwa, job.Id.Value, false, null, default);
        Assert.True(disabled.IsOk, disabled.Code);
    }

    [Fact]
    public async Task An_unknown_deleteMode_is_invalid_request_on_create_and_on_update()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var definition = w.Command().Definition with { DeleteMode = "purge" };

        var created = await w.Create().ExecuteAsync(w.Pwa, w.Command() with { Definition = definition }, null, default);
        var updated = await new UpdateJob(w.Support(), w.Jobs, new InlineUnitOfWork(), w.Lock).ExecuteAsync(w.Pwa, job.Id.Value, 1, definition, null, default);

        Assert.Equal("invalid_request", created.Code);
        Assert.Equal("invalid_request", updated.Code);
    }

    [Fact]
    public async Task Update_renames_bumps_the_revision_and_audits_job_updated()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var update = new UpdateJob(w.Support(), w.Jobs, new InlineUnitOfWork(), w.Lock);

        var outcome = await update.ExecuteAsync(w.Pwa, job.Id.Value, 1, w.Command("Nuevo", "DCIM").Definition, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.Equal(2, outcome.Value!.Revision);
        Assert.Equal("Nuevo", job.Name);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.JobUpdated, record.Action);
        Assert.Equal("2", record.Details["revision"]);
    }

    [Fact]
    public async Task A_Job_of_another_owner_is_job_not_found_and_audited_while_a_missing_one_is_not()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var stranger = new CurrentPrincipal(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);
        var manage = w.Manage();

        var foreign = await manage.DeleteAsync(stranger, job.Id.Value, null, default);
        var absent = await manage.DeleteAsync(stranger, Guid.NewGuid(), null, default);

        Assert.Equal("job_not_found", foreign.Code);
        Assert.Equal("job_not_found", absent.Code);
        Assert.False(job.IsDeleted);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
    }

    [Fact]
    public async Task Run_now_stamps_the_request_and_on_a_disabled_Job_is_job_disabled()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var manage = w.Manage();

        var run = await manage.RequestRunAsync(w.Pwa, job.Id.Value, null, default);
        Assert.True(run.IsOk, run.Code);
        Assert.Equal(JobWorld.Now, run.Value);
        Assert.Equal(BackupAuditActions.JobRunRequested, w.Audit.Records.Last().Action);

        Assert.True((await manage.SetEnabledAsync(w.Pwa, job.Id.Value, false, null, default)).IsOk);
        Assert.Equal(BackupAuditActions.JobDisabled, w.Audit.Records.Last().Action);
        Assert.Equal("job_disabled", (await manage.RequestRunAsync(w.Pwa, job.Id.Value, null, default)).Code);
    }

    [Fact]
    public async Task Delete_marks_the_Job_deleted_and_audits_it()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();

        var outcome = await w.Manage().DeleteAsync(w.Pwa, job.Id.Value, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        Assert.True(job.IsDeleted);
        Assert.Equal(BackupAuditActions.JobDeleted, Assert.Single(w.Audit.Records).Action);
    }

    [Theory]
    [InlineData(PrincipalType.User, SessionKind.Pwa, null, null)]
    [InlineData(PrincipalType.Device, SessionKind.Device, "session_kind_not_allowed", "Device")]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient, "interactive_session_required", "User")]
    [InlineData(PrincipalType.Token, SessionKind.OAuthClient, "interactive_session_required", "Token")]
    public async Task Manage_session_check_lets_only_a_Pwa_session_through_and_audits_the_denial(PrincipalType type, SessionKind kind, string? code, string? audited)
    {
        var audit = new FakeAuditLog();
        var principal = new CurrentPrincipal(type, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.User, null, Guid.NewGuid(), kind);

        var result = await new CheckManageSession(audit, new FakeClock(JobWorld.Now)).ExecuteAsync(principal, "jobs.create", "10.0.0.1", default);

        Assert.Equal(code, result);
        if (code is null)
        {
            Assert.Empty(audit.Records);
            return;
        }
        var record = Assert.Single(audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(code, record.Details["reason"]);
        Assert.Equal("jobs.create", record.Details["operation"]);
        Assert.Equal(audited, record.Principal.Type.ToString());
    }
}
