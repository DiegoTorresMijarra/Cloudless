using DeviceCloud.Audit.Contracts;
using DeviceCloud.Backup.Application.Health;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;
using Xunit;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Health;

/// <summary>Issue 0150 (backup.md 14.2): composition and ordering of the Backup health panel and who may read it.</summary>
public sealed class BackupHealthTests
{
    private static readonly DateTimeOffset Now = JobWorld.Now;

    private sealed class World
    {
        public JobWorld Jobs { get; } = new();
        public List<IdentityUserSummary> Users { get; } = [];
        public List<IdentityDeviceSummary> Devices { get; } = [];
        public List<BackupMaintenanceRun> Maintenance { get; } = [];

        public IdentityDeviceSummary Device(string name, string userName, IdentityDeviceStatus status = IdentityDeviceStatus.Active,
            IdentityDevicePlatform platform = IdentityDevicePlatform.Android)
        {
            var user = Users.FirstOrDefault(u => u.UserName == userName);
            if (user is null)
                Users.Add(user = new IdentityUserSummary(Guid.NewGuid(), userName, userName, GlobalRole.User, IdentityUserStatus.Active, null));
            var device = new IdentityDeviceSummary(Guid.NewGuid(), user.Id, name, platform, status);
            Devices.Add(device);
            return device;
        }

        public void Contact(IdentityDeviceSummary device, DateTimeOffset at) => Jobs.States.Stored[device.Id] = new DeviceBackupState
        {
            DeviceId = new DeviceId(device.Id), UserId = new DomainUserId(device.UserId), LastContactAt = at, LastProtocolVersion = 1,
        };

        public BackupJob Job(IdentityDeviceSummary device, string name)
        {
            var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(device.Id), new DomainUserId(device.UserId), name,
                name.ToUpperInvariant(), new SpaceId(Guid.NewGuid()), new NodeId(Guid.NewGuid()), new NodeId(Guid.NewGuid()),
                Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
                [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DomainUserId(device.UserId), Now.AddDays(-30)));
            Jobs.Jobs.Stored.Add(job);
            return job;
        }

        public BackupRun Run(BackupJob job, DateTimeOffset at, bool finished = true)
        {
            var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, at);
            if (finished)
            {
                run.BeginClosing(at);
                run.BeginLinking(Guid.NewGuid(), 100, at);
                run.ActivateUploads(at);
                run.Complete(false, at.AddMinutes(5));
            }
            Jobs.Runs.Stored.Add(run);
            return run;
        }

        private IBackupQueries Queries()
        {
            var (identity, i) = Fake<IIdentityQueries>.Create();
            i.Members[nameof(IIdentityQueries.ListActiveDevicesAsync)] = a => (IReadOnlyList<IdentityDeviceSummary>)
                Devices.Where(d => d.Status != IdentityDeviceStatus.Revoked).Skip((int)a[0]!).Take(Math.Min((int)a[1]!, 500)).ToList();
            i.Members[nameof(IIdentityQueries.ListAllDevicesAsync)] = a =>
                (IReadOnlyList<IdentityDeviceSummary>)Devices.Skip((int)a[0]!).Take(Math.Min((int)a[1]!, 500)).ToList();
            i.Members[nameof(IIdentityQueries.ListUsersAsync)] = a =>
            {
                var filter = (IdentityUserFilter)a[0]!;
                return (IReadOnlyList<IdentityUserSummary>)Users.Skip(filter.Skip).Take(Math.Min(filter.Take, 500)).ToList();
            };
            i.Members[nameof(IIdentityQueries.GetUserSummaryAsync)] = a => Users.FirstOrDefault(u => u.Id == (Guid)a[0]!);
            var (maintenance, m) = Fake<IBackupMaintenanceRuns>.Create();
            m.Members[nameof(IBackupMaintenanceRuns.ListLatestAsync)] = a => (IReadOnlyList<BackupMaintenanceRun>)Maintenance
                .Where(r => a[0] is null || r.Kind == (BackupMaintenanceKind)a[0]!).GroupBy(r => r.Kind)
                .SelectMany(g => g.OrderByDescending(r => r.StartedAt).Take((int)a[1]!)).ToList();
            return new BackupQueries(Jobs.Jobs, Jobs.Runs, Jobs.States, identity, maintenance, Jobs.Releases);
        }

        public Task<BackupHealth> HealthAsync(bool includeRevoked = false) => Queries().GetHealthAsync(includeRevoked, default);

        public Task<JobOutcome<BackupHealth>> ExecuteAsync(CurrentPrincipal principal) =>
            new GetBackupHealth(Queries(), Jobs.Audit, Jobs.Clock).ExecuteAsync(principal, false, "192.0.2.1", default);
    }

    [Fact]
    public async Task The_Device_with_an_overdue_Job_comes_first_with_its_data()
    {
        var w = new World();
        var mobile = w.Device("Móvil", "pablo");
        w.Contact(mobile, Now.AddDays(-3));
        var upToDate = w.Job(mobile, "Fotos");
        var mobileRun = w.Run(upToDate, Now.AddHours(-1));
        upToDate.RecordSuccessfulRun(Now.AddHours(-1));

        var laptop = w.Device("Portátil", "lucia", platform: IdentityDevicePlatform.Linux);
        w.Contact(laptop, Now.AddMinutes(-10));
        var overdue = w.Job(laptop, "Documentos");
        var oldRun = w.Run(overdue, Now.AddDays(-3));
        var lastRun = w.Run(overdue, Now.AddDays(-1), finished: false);
        overdue.RecordSuccessfulRun(Now.AddDays(-3));
        overdue.MarkOverdue(Now.AddDays(-1));

        var health = await w.HealthAsync();

        Assert.Equal(["Portátil", "Móvil"], health.Devices.Select(d => d.DeviceName));
        Assert.Equal(1, health.OverdueJobs);
        var first = health.Devices[0];
        Assert.Equal((laptop.Id, "linux", "active", laptop.UserId, "lucia"), (first.DeviceId, first.Platform, first.Status, first.UserId, first.UserName));
        Assert.Equal(Now.AddMinutes(-10), first.LastContactAt);
        var job = Assert.Single(first.Jobs);
        Assert.Equal((overdue.Id.Value, "Documentos", true), (job.JobId, job.Name, job.Enabled));
        Assert.Equal(lastRun.Id.Value, job.LastRun!.RunId);
        Assert.NotEqual(oldRun.Id.Value, job.LastRun.RunId);
        Assert.Equal((JobView.Snake(lastRun.State), Now.AddDays(-1)), (job.LastRun.State, job.LastRun.StartedAt));
        Assert.Null(job.LastRun.FinishedAt);
        Assert.Equal(Now.AddDays(-3), job.LastSuccessfulRunAt);
        Assert.Equal(Now.AddDays(-1), job.OverdueSince);
        Assert.Equal(mobileRun.Id.Value, health.Devices[1].Jobs[0].LastRun!.RunId);
        Assert.Equal("completed", health.Devices[1].Jobs[0].LastRun!.State);
        Assert.Null(health.Devices[1].Jobs[0].OverdueSince);
    }

    [Fact]
    public async Task Devices_order_by_the_oldest_overdue_Job_then_by_the_oldest_contact_never_contacted_first()
    {
        var w = new World();
        var recent = w.Device("recent", "lucia");
        w.Contact(recent, Now.AddHours(-1));
        var stale = w.Device("stale", "lucia");
        w.Contact(stale, Now.AddDays(-9));
        w.Device("never", "lucia");
        var late = w.Device("late", "lucia");
        w.Contact(late, Now);
        w.Job(late, "a").MarkOverdue(Now.AddDays(-1));
        var later = w.Device("later", "pablo");
        w.Contact(later, Now);
        w.Job(later, "a").MarkOverdue(Now.AddHours(-1));
        w.Job(later, "b").MarkOverdue(Now.AddDays(-5));

        var health = await w.HealthAsync();

        Assert.Equal(["later", "late", "never", "stale", "recent"], health.Devices.Select(d => d.DeviceName));
        Assert.Equal(3, health.OverdueJobs);
        Assert.Null(health.Devices[2].LastContactAt);
        Assert.Empty(health.Devices[2].Jobs);
    }

    [Fact]
    public async Task Revoked_Devices_appear_only_when_asked_and_deleted_Jobs_never()
    {
        var w = new World();
        var live = w.Device("live", "lucia");
        w.Job(live, "gone").Delete(new DomainUserId(live.UserId), Now);
        var revoked = w.Device("revoked", "lucia", IdentityDeviceStatus.Revoked);
        w.Device("relink", "lucia", IdentityDeviceStatus.RelinkRequired);
        Assert.NotEqual(default, revoked.Id);

        var normal = await w.HealthAsync();
        var all = await w.HealthAsync(includeRevoked: true);

        Assert.Equal(["live", "relink"], normal.Devices.Select(d => d.DeviceName).Order(StringComparer.Ordinal));
        Assert.Equal("relink_required", normal.Devices.Single(d => d.DeviceName == "relink").Status);
        Assert.Empty(normal.Devices.Single(d => d.DeviceName == "live").Jobs);
        Assert.Equal("revoked", all.Devices.Single(d => d.DeviceName == "revoked").Status);
    }

    [Fact]
    public async Task Every_maintenance_job_is_listed_with_its_last_run()
    {
        var w = new World();
        w.Maintenance.Add(new BackupMaintenanceRun
        {
            Id = Guid.NewGuid(), Kind = BackupMaintenanceKind.AbandonRuns, StartedAt = Now.AddHours(-1), FinishedAt = Now.AddHours(-1).AddSeconds(3),
            Status = MaintenanceStatus.Succeeded,
        });
        w.Maintenance.Add(new BackupMaintenanceRun { Id = Guid.NewGuid(), Kind = BackupMaintenanceKind.DetectOverdue, StartedAt = Now, Status = MaintenanceStatus.Running });

        var health = await w.HealthAsync();

        Assert.Equal(Enum.GetValues<BackupMaintenanceKind>().Length, health.Maintenance.Count);
        var abandon = health.Maintenance.Single(m => m.Kind == "abandon-runs");
        Assert.Equal(new BackupHealthLastRun(Now.AddHours(-1), Now.AddHours(-1).AddSeconds(3), "Succeeded"), abandon.LastRun);
        Assert.False(abandon.Running);
        Assert.True(health.Maintenance.Single(m => m.Kind == "detect-overdue").Running);
        Assert.Null(health.Maintenance.Single(m => m.Kind == "purge-run-entries").LastRun);
    }

    [Theory]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.User)]
    public async Task Only_a_superadmin_reads_it_and_the_refusal_is_audited(GlobalRole role)
    {
        var w = new World();
        var id = Guid.NewGuid();

        var outcome = await w.ExecuteAsync(new CurrentPrincipal(PrincipalType.User, id, id, role, null, Guid.NewGuid(), SessionKind.Pwa));

        Assert.Equal("superadmin_required", outcome.Code);
        var record = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.access.denied", AuditOutcome.Denied), (record.Action, record.Outcome));
        Assert.Equal("health.get", record.Details["operation"]);
        Assert.Equal("superadmin_required", record.Details["reason"]);
    }

    [Fact]
    public async Task The_superadmin_reads_it_without_leaving_an_audit_record()
    {
        var w = new World();
        w.Device("Móvil", "pablo");
        var id = Guid.NewGuid();

        var outcome = await w.ExecuteAsync(new CurrentPrincipal(PrincipalType.User, id, id, GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa));

        Assert.Equal("Móvil", Assert.Single(outcome.Value!.Devices).DeviceName);
        Assert.Empty(w.Jobs.Audit.Records);
    }

    [Fact]
    public async Task The_panel_compares_each_agent_with_the_catalogue_and_warns_about_the_excluded_packages()
    {
        var w = new World();
        var laptop = w.Device("Portátil", "lucia", platform: IdentityDevicePlatform.Windows);
        w.Jobs.States.Stored[laptop.Id] = new DeviceBackupState
        {
            DeviceId = new DeviceId(laptop.Id), UserId = new DomainUserId(laptop.UserId), LastContactAt = Now, LastProtocolVersion = 1,
            AgentProduct = "devicecloud-agent-pc", AgentVersion = "1.4.2", AgentOs = "windows", AgentArch = "x64", AgentReportedAt = Now,
        };
        w.Jobs.Releases.Publish("1.5.0");
        w.Jobs.Releases.Snapshot = w.Jobs.Releases.Snapshot with
        {
            Exclusions = [new DeviceCloud.Backup.Application.Ports.AgentPackageExclusion("devicecloud-agent_1.5.0_amd64.deb", "mismatch")],
        };

        var health = await w.HealthAsync();

        var device = Assert.Single(health.Devices);
        Assert.Equal(("1.5.0", true), (device.LatestAgentVersion, device.UpdateAvailable));
        Assert.Equal([new BackupHealthAgentPackage("devicecloud-agent_1.5.0_amd64.deb", "mismatch")], health.AgentPackageWarnings ?? []);
    }
}
