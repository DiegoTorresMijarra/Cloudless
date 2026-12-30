using DeviceCloud.Backup.Contracts;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0282: "run now" asked by an AI credential (backup.md 17.1).</summary>
public sealed class AiRunNowTests
{
    private static CurrentPrincipal Ai(Guid user, bool oauth, GlobalRole role = GlobalRole.User) => oauth
        ? new(PrincipalType.User, user, user, role, null, Guid.NewGuid(), SessionKind.OAuthClient) { GrantId = Guid.NewGuid() }
        : new(PrincipalType.Token, Guid.NewGuid(), user, role, new TokenScope([Guid.NewGuid()], [NodeActions.BackupManage]), null, null) { TokenKind = TokenCredentialKind.Ai };

    private static Func<CurrentPrincipal, string, Guid, AuthorizationDecision> Root(bool read, bool manage) => (_, action, _) =>
        (action == NodeActions.Read ? read : manage) ? new AuthorizationDecision.Allowed(false)
            : new AuthorizationDecision.Denied(read ? DenialReason.OutOfTokenScope : DenialReason.NodeNotFound);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_AI_of_the_owner_with_backup_manage_on_the_DeviceRoot_asks_for_a_run(bool oauth)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        var ai = Ai(w.Owner, oauth);

        var run = await w.Manage().RequestRunAsync(ai, job.Id.Value, null, default);

        Assert.True(run.IsOk, run.Code);
        var record = w.Audit.Records.Last();
        Assert.Equal(BackupAuditActions.JobRunRequested, record.Action);
        Assert.Equal(oauth ? AuditPrincipal.User(w.Owner) : AuditPrincipal.Token(ai.PrincipalId, w.Owner), record.Principal);
        Assert.Contains(w.Authorized, a => a.Action == NodeActions.BackupManage && a.Node == w.CreatedRoot);
    }

    [Theory]
    [InlineData(true, false, "node_action_denied")]
    [InlineData(false, false, "job_not_found")]
    public async Task Without_backup_manage_nothing_is_requested(bool read, bool manage, string code)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        w.Rule = Root(read, manage);

        var run = await w.Manage().RequestRunAsync(Ai(w.Owner, false), job.Id.Value, null, default);

        Assert.Equal(code, run.Code);
        var record = Assert.Single(w.Audit.Records);
        Assert.Equal(BackupAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
    }

    [Theory]
    [InlineData(GlobalRole.Superadmin)]
    [InlineData(GlobalRole.Admin)]
    public async Task The_AI_of_another_user_does_not_see_the_Job(GlobalRole role)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();

        var run = await w.Manage().RequestRunAsync(Ai(Guid.NewGuid(), false, role), job.Id.Value, null, default);

        Assert.Equal("job_not_found", run.Code);
        Assert.Empty(w.Authorized);
    }

    [Theory]
    [InlineData(true, "job_disabled")]
    [InlineData(false, "node_action_denied")]
    public async Task A_disabled_Job_is_only_told_to_who_may_run_it(bool manage, string code)
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        Assert.True((await w.Manage().SetEnabledAsync(w.Pwa, job.Id.Value, false, null, default)).IsOk);
        w.Rule = Root(true, manage);

        Assert.Equal(code, (await w.Manage().RequestRunAsync(Ai(w.Owner, false), job.Id.Value, null, default)).Code);
    }

    [Fact]
    public async Task A_revoked_Device_is_device_not_active()
    {
        var w = new JobWorld();
        var job = await w.StoredJobAsync();
        w.DeviceStatus = IdentityDeviceStatus.Revoked;

        Assert.Equal("device_not_active", (await w.Manage().RequestRunAsync(Ai(w.Owner, false), job.Id.Value, null, default)).Code);
    }
}
