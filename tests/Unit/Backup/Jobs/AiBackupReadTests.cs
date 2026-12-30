using System.Text.Json;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0280 (backup.md 17.1): the backup reads of an AI credential; its own Devices, with <c>read</c> on the DeviceRoot, never a client path.</summary>
public sealed class AiBackupReadTests
{
    public enum Kind { AiToken, OAuthClient }

    private static CurrentPrincipal Ai(Kind kind, Guid user, GlobalRole role = GlobalRole.User) => kind == Kind.AiToken
        ? new(PrincipalType.Token, Guid.NewGuid(), user, role, new TokenScope([Guid.NewGuid()], [NodeActions.Read]), null, null) { TokenKind = TokenCredentialKind.Ai }
        : new(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.OAuthClient) { GrantId = Guid.NewGuid() };

    private static void OutOfScope(JobWorld w) => w.Rule = (_, _, _) => new AuthorizationDecision.Denied(DenialReason.OutOfTokenScope);

    private static BackupRun AddRun(JobWorld w, BackupJob job)
    {
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, JobWorld.Now.AddHours(-1));
        run.BeginClosing(JobWorld.Now.AddMinutes(-50));
        run.BeginLinking(Guid.NewGuid(), 100, JobWorld.Now.AddMinutes(-49));
        run.ActivateUploads(JobWorld.Now.AddMinutes(-48));
        run.Complete(false, JobWorld.Now.AddMinutes(-47));
        run.SetStat("uploaded", 3);
        w.Runs.Stored.Add(run);
        return run;
    }

    private static void AddPending(JobWorld w, BackupJob job, BackupRun run, int files) =>
        w.Pendings.Stored.Add(new PendingDeletion
        {
            Id = PendingDeletionId.New(), JobId = job.Id, RunId = run.Id, DeviceId = job.DeviceId, UserId = job.OwnerUserId,
            State = PendingDeletionState.Pending, FileCount = files, CreatedAt = JobWorld.Now, ExpiresAt = JobWorld.Now.AddDays(7),
        });

    [Theory]
    [InlineData(Kind.AiToken)]
    [InlineData(Kind.OAuthClient)]
    public async Task The_overview_of_the_own_Device_has_the_Job_its_last_Run_and_the_pending_counter_without_client_paths(Kind kind)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job);
        AddPending(w, job, run, 42);

        var outcome = await w.Overview().GetAsync(Ai(kind, w.Owner), null, null, default);

        Assert.True(outcome.IsOk, outcome.Code);
        var device = Assert.Single(outcome.Value!.Devices);
        Assert.Equal((w.DeviceId, "Móvil", "android", "active"), (device.DeviceId, device.Name, device.Platform, device.Status));
        var seen = Assert.Single(device.Jobs);
        Assert.Equal((job.Id.Value, "Fotos", true, w.Target, 42), (seen.JobId, seen.Name, seen.Enabled, seen.TargetNodeId, seen.DeletionPending));
        Assert.Equal("interval", seen.Schedule.Kind);
        Assert.Equal(["DCIM"], seen.Sources.Select(s => s.Name));
        Assert.Equal((run.Id.Value, "completed", 3), (seen.LastRun!.RunId, seen.LastRun.Status, seen.LastRun.Stats.Uploaded));
        Assert.DoesNotContain("storage/emulated", JsonSerializer.Serialize(outcome.Value));
        Assert.Contains(w.Authorized, a => a.Action == NodeActions.Read && a.Node == w.CreatedRoot);
        Assert.Equal(1, w.Pendings.BatchReads);
    }

    [Fact]
    public async Task The_overview_keeps_the_Device_and_drops_the_Job_whose_DeviceRoot_the_credential_cannot_read()
    {
        var w = new JobWorld();
        await w.StoredJobAsync();
        OutOfScope(w);

        var outcome = await w.Overview().GetAsync(Ai(Kind.AiToken, w.Owner), null, null, default);

        var device = Assert.Single(outcome.Value!.Devices);
        Assert.Empty(device.Jobs);
    }

    [Theory]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task The_overview_has_no_Device_of_another_user_whatever_the_role(GlobalRole role)
    {
        var w = new JobWorld();
        await w.StoredJobAsync();
        var manager = Guid.NewGuid();

        var all = await w.Overview().GetAsync(Ai(Kind.AiToken, manager, role), null, null, default);
        var one = await w.Overview().GetAsync(Ai(Kind.AiToken, manager, role), w.DeviceId, null, default);

        Assert.True(all.IsOk, all.Code);
        Assert.Empty(all.Value!.Devices);
        Assert.Equal("device_not_found", one.Code);
        Assert.Equal([(BackupAuditActions.AccessDenied, AuditOutcome.Denied)], w.Audit.Records.Select(r => (r.Action, r.Outcome)));
    }

    [Fact]
    public async Task The_overview_of_a_given_Device_leaves_out_the_others_of_the_owner()
    {
        var w = new JobWorld();
        w.OtherDevices.Add(new IdentityDeviceSummary(Guid.NewGuid(), w.Owner, "Portátil", IdentityDevicePlatform.Linux, IdentityDeviceStatus.RelinkRequired));

        var all = await w.Overview().GetAsync(Ai(Kind.AiToken, w.Owner), null, null, default);
        var one = await w.Overview().GetAsync(Ai(Kind.AiToken, w.Owner), w.OtherDevices[0].Id, null, default);

        Assert.Equal(2, all.Value!.Devices.Count);
        Assert.Equal(("linux", "relink_required"), (Assert.Single(one.Value!.Devices).Platform, one.Value.Devices[0].Status));
    }

    [Fact]
    public async Task The_overview_is_not_for_an_ApiKey_nor_for_a_Device()
    {
        var w = new JobWorld();
        var apiKey = Ai(Kind.AiToken, w.Owner) with { TokenKind = TokenCredentialKind.ApiKey };

        Assert.Equal("interactive_session_required", (await w.Overview().GetAsync(apiKey, null, null, default)).Code);
        Assert.Equal("interactive_session_required", (await w.Overview().GetAsync(w.DevicePrincipal, null, null, default)).Code);
    }

    [Theory]
    [InlineData(Kind.AiToken)]
    [InlineData(Kind.OAuthClient)]
    public async Task ListJobs_and_GetJob_give_an_AI_credential_no_client_path_and_only_the_trimmed_path_of_the_DeviceRoot(Kind kind)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        AddRun(w, job);
        // The credential reads the DeviceRoot but not the root of its Space.
        w.Rule = (_, _, node) => node == w.Space ? new AuthorizationDecision.Denied(DenialReason.OutOfTokenScope) : new AuthorizationDecision.Allowed(false);

        var list = await w.QueryJobs().ListAsync(Ai(kind, w.Owner), null, null, null, default);
        var one = await w.QueryJobs().GetAsync(Ai(kind, w.Owner), job.Id.Value, null, default);

        Assert.True(list.IsOk, list.Code);
        Assert.True(one.IsOk, one.Code);
        foreach (var view in new[] { Assert.Single(list.Value!), one.Value! })
        {
            Assert.True(view.ClientPathsHidden);
            Assert.Equal("", Assert.Single(view.Sources).ClientPath);
            Assert.Equal("/…/Móvil", view.DeviceRootPath);
            Assert.NotNull(view.LastRun);
        }
    }

    [Fact]
    public async Task Outside_the_scope_a_Job_and_its_Runs_do_not_exist_for_an_AI_credential()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job);
        OutOfScope(w);
        var ai = Ai(Kind.AiToken, w.Owner);

        var list = await w.QueryJobs().ListAsync(ai, null, null, null, default);
        Assert.True(list.IsOk, list.Code);
        Assert.Empty(list.Value!);
        Assert.Equal("job_not_found", (await w.QueryJobs().GetAsync(ai, job.Id.Value, null, default)).Code);
        Assert.Equal("job_not_found", (await w.Query().ListRunsAsync(ai, job.Id.Value, null, null, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Get().GetDetailAsync(ai, run.Id.Value, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Query().GetIssuesAsync(ai, run.Id.Value, null, default)).Code);
        Assert.All(w.Audit.Records, r => Assert.Equal((BackupAuditActions.AccessDenied, AuditOutcome.Denied), (r.Action, r.Outcome)));
        Assert.Equal(4, w.Audit.Records.Count);
    }

    [Theory]
    [InlineData(Kind.AiToken)]
    [InlineData(Kind.OAuthClient)]
    public async Task Inside_the_scope_the_owner_reads_the_Runs_and_the_incidents(Kind kind)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job);
        var ai = Ai(kind, w.Owner);

        var list = await w.Query().ListRunsAsync(ai, job.Id.Value, null, null, null, default);
        var detail = await w.Get().GetDetailAsync(ai, run.Id.Value, null, default);
        var issues = await w.Query().GetIssuesAsync(ai, run.Id.Value, null, default);

        Assert.True(list.IsOk, list.Code);
        Assert.True(detail.IsOk, detail.Code);
        Assert.True(issues.IsOk, issues.Code);
        Assert.Equal([run.Id.Value], list.Value!.Items.Select(i => i.Id));
        Assert.Equal(3, detail.Value!.Stats.Uploaded);
    }

    [Theory]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task A_managing_AI_credential_reads_nothing_of_another_user(GlobalRole role)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job);
        var manager = Ai(Kind.AiToken, Guid.NewGuid(), role);

        Assert.Equal("job_not_found", (await w.QueryJobs().GetAsync(manager, job.Id.Value, null, default)).Code);
        Assert.Equal("job_not_found", (await w.Query().ListRunsAsync(manager, job.Id.Value, null, null, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Get().GetDetailAsync(manager, run.Id.Value, null, default)).Code);
        Assert.Equal("run_not_found", (await w.Query().GetIssuesAsync(manager, run.Id.Value, null, default)).Code);
        Assert.Equal("user_not_manageable", (await w.QueryJobs().ListAsync(manager, null, w.Owner, null, default)).Code);
        Assert.Equal("device_not_found", (await w.QueryJobs().ListAsync(manager, w.DeviceId, null, null, default)).Code);
    }

    [Fact]
    public async Task An_AI_credential_cancels_nothing_and_the_agent_read_of_a_Run_stays_closed_to_it()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var run = AddRun(w, job);
        var ai = Ai(Kind.AiToken, w.Owner);

        Assert.Equal("interactive_session_required", (await w.Cancel().CancelAsync(ai, run.Id.Value, false, null, default)).Code);
        Assert.Equal("interactive_session_required", (await w.Get().GetAsync(ai, run.Id.Value, null, default)).Code);
    }
}
