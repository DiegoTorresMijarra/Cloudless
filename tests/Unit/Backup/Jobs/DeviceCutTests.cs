using System.Text.Json;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0122: the handlers of DeviceRevoked and UserDeactivated, ReconcileDevices and the maintenance record (backup.md 6.11 and 6.12).</summary>
public sealed class DeviceCutTests
{
    private static BackupRun Active(JobWorld w, Guid device, Guid user, string name, DateTimeOffset? at = null)
    {
        var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(device), new DomainUserId(user), name, name.ToUpperInvariant(),
            new SpaceId(w.Space), new NodeId(w.Target), new NodeId(w.CreatedRoot), Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
            [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, new DomainUserId(user), JobWorld.Now));
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, at ?? JobWorld.Now.AddMinutes(-5));
        w.Runs.Stored.Add(run);
        return run;
    }

    private static (IIdentityQueries Queries, Fake<IIdentityQueries> Fake) Identity(Dictionary<Guid, IdentityDeviceSummary> devices, HashSet<Guid> inactiveUsers)
    {
        var (queries, f) = Fake<IIdentityQueries>.Create();
        f.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a => devices.GetValueOrDefault((Guid)a[0]!);
        f.Members[nameof(IIdentityQueries.IsUserActiveAsync)] = a => !inactiveUsers.Contains((Guid)a[0]!);
        return (queries, f);
    }

    private static IdentityDeviceSummary Summary(Guid device, Guid user, IdentityDeviceStatus status, DateTimeOffset? relinkedAt = null) =>
        new(device, user, "Móvil", IdentityDevicePlatform.Android, status, relinkedAt);

    [Fact]
    public async Task DeviceRevoked_cancels_the_active_Runs_of_the_Device_only_and_cleans_up()
    {
        var w = new JobWorld();
        var other = Guid.NewGuid();
        var mine = Active(w, w.DeviceId, w.Owner, "Fotos");
        var foreign = Active(w, other, w.Owner, "Otro");
        var handlers = new DeviceCutHandlers(w.Runs, w.Terminator());

        await handlers.HandleAsync(new DeviceRevoked(w.DeviceId, w.Owner), default);

        Assert.Equal(RunState.Cancelled, mine.State);
        Assert.Equal(EndReasons.DeviceRevoked, mine.EndReason);
        Assert.Equal(RunState.Planning, foreign.State);
        var failed = Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published));
        Assert.Equal(BackupRunFailureState.Cancelled, failed.State);
        Assert.Equal(EndReasons.DeviceRevoked, failed.EndReason);
        Assert.Equal([(mine.Id.Value, EndReasons.DeviceRevoked)], w.CancelledUploads);
        Assert.Equal([("BackupRun", mine.Id.Value, "Completed")], w.Released);
        Assert.Equal(BackupAuditActions.RunFinished, Assert.Single(w.Audit.Records).Action);
    }

    [Fact]
    public async Task DeviceRevoked_twice_is_idempotent_one_event_and_one_audit()
    {
        var w = new JobWorld();
        Active(w, w.DeviceId, w.Owner, "Fotos");
        Active(w, w.DeviceId, w.Owner, "Docs");
        var handlers = new DeviceCutHandlers(w.Runs, w.Terminator());

        await handlers.HandleAsync(new DeviceRevoked(w.DeviceId, w.Owner), default);
        await handlers.HandleAsync(new DeviceRevoked(w.DeviceId, w.Owner), default);

        Assert.Equal(2, w.Events.Published.Count);
        Assert.Equal(2, w.Audit.Records.Count);
        Assert.Equal(2, w.CancelledUploads.Count);
    }

    [Fact]
    public async Task UserDeactivated_cancels_the_Runs_of_every_Device_of_the_user_and_nobody_elses()
    {
        var w = new JobWorld();
        var pc = Guid.NewGuid();
        var mobile = Active(w, w.DeviceId, w.Owner, "Fotos");
        var computer = Active(w, pc, w.Owner, "Docs");
        var stranger = Active(w, Guid.NewGuid(), Guid.NewGuid(), "Ajeno");
        var handlers = new DeviceCutHandlers(w.Runs, w.Terminator());

        await handlers.HandleAsync(new UserDeactivated(w.Owner, Guid.NewGuid()), default);

        Assert.Equal((RunState.Cancelled, EndReasons.UserDeactivated), (mobile.State, mobile.EndReason));
        Assert.Equal((RunState.Cancelled, EndReasons.UserDeactivated), (computer.State, computer.EndReason));
        Assert.Equal(RunState.Planning, stranger.State);
        Assert.Equal(2, w.Events.Published.Count);
        Assert.All(w.Events.Published.Cast<BackupRunFailed>(), e => Assert.Equal(EndReasons.UserDeactivated, e.EndReason));
        Assert.Equal(2, w.Released.Count);
    }

    [Fact]
    public async Task UserDeactivated_keeps_the_terminal_Runs_untouched()
    {
        var w = new JobWorld();
        var done = Active(w, w.DeviceId, w.Owner, "Fotos");
        done.Fail(EndReasons.DeviceRelinkRequired, JobWorld.Now);
        var live = Active(w, w.DeviceId, w.Owner, "Docs");
        var handlers = new DeviceCutHandlers(w.Runs, w.Terminator());

        await handlers.HandleAsync(new UserDeactivated(w.Owner, Guid.NewGuid()), default);

        Assert.Equal(EndReasons.DeviceRelinkRequired, done.EndReason);
        Assert.Equal(EndReasons.UserDeactivated, live.EndReason);
        Assert.Equal(live.Id.Value, Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published)).RunId);
    }

    [Fact]
    public async Task Reconcile_fails_the_Runs_of_a_Device_in_relink_required()
    {
        var w = new JobWorld();
        var run = Active(w, w.DeviceId, w.Owner, "Fotos");
        var (queries, _) = Identity(new() { [w.DeviceId] = Summary(w.DeviceId, w.Owner, IdentityDeviceStatus.RelinkRequired) }, []);

        var result = await new ReconcileDevices(w.Runs, queries, w.Terminator()).ExecuteAsync(default);

        Assert.Equal((RunState.Failed, EndReasons.DeviceRelinkRequired), (run.State, run.EndReason));
        Assert.Equal(1, result.Cut);
        Assert.Equal(BackupRunFailureState.Failed, Assert.IsType<BackupRunFailed>(Assert.Single(w.Events.Published)).State);
        Assert.Single(w.Released);
    }

    [Fact]
    public async Task Reconcile_repairs_a_lost_revocation_and_a_lost_deactivation_and_a_Device_that_no_longer_exists()
    {
        var w = new JobWorld();
        var revokedDevice = Guid.NewGuid();
        var deactivatedDevice = Guid.NewGuid();
        var goneDevice = Guid.NewGuid();
        var deactivatedUser = Guid.NewGuid();
        var revoked = Active(w, revokedDevice, w.Owner, "A");
        var deactivated = Active(w, deactivatedDevice, deactivatedUser, "B");
        var gone = Active(w, goneDevice, w.Owner, "C");
        var (queries, _) = Identity(new()
        {
            [revokedDevice] = Summary(revokedDevice, w.Owner, IdentityDeviceStatus.Revoked),
            [deactivatedDevice] = Summary(deactivatedDevice, deactivatedUser, IdentityDeviceStatus.Active),
        }, [deactivatedUser]);

        var result = await new ReconcileDevices(w.Runs, queries, w.Terminator()).ExecuteAsync(default);

        Assert.Equal((RunState.Cancelled, EndReasons.DeviceRevoked), (revoked.State, revoked.EndReason));
        Assert.Equal((RunState.Cancelled, EndReasons.UserDeactivated), (deactivated.State, deactivated.EndReason));
        Assert.Equal((RunState.Cancelled, EndReasons.DeviceRevoked), (gone.State, gone.EndReason));
        Assert.Equal(3, result.Cut);
        Assert.Equal(3, result.Devices);
    }

    [Fact]
    public async Task Reconcile_fails_only_the_Runs_that_started_before_the_relink()
    {
        var w = new JobWorld();
        var relinkedAt = JobWorld.Now.AddMinutes(-3);
        var before = Active(w, w.DeviceId, w.Owner, "Fotos", JobWorld.Now.AddMinutes(-10));
        var after = Active(w, w.DeviceId, w.Owner, "Docs", JobWorld.Now.AddMinutes(-1));
        var (queries, _) = Identity(new() { [w.DeviceId] = Summary(w.DeviceId, w.Owner, IdentityDeviceStatus.Active, relinkedAt) }, []);

        await new ReconcileDevices(w.Runs, queries, w.Terminator()).ExecuteAsync(default);

        Assert.Equal((RunState.Failed, EndReasons.DeviceRelinkRequired), (before.State, before.EndReason));
        Assert.Equal(RunState.Planning, after.State);
    }

    [Fact]
    public async Task Reconcile_leaves_a_healthy_Device_alone_and_a_second_pass_changes_nothing()
    {
        var w = new JobWorld();
        var healthy = Active(w, w.DeviceId, w.Owner, "Fotos");
        var sick = Active(w, Guid.NewGuid(), w.Owner, "Docs");
        var (queries, _) = Identity(new()
        {
            [w.DeviceId] = Summary(w.DeviceId, w.Owner, IdentityDeviceStatus.Active, JobWorld.Now.AddDays(-1)),
            [sick.DeviceId.Value] = Summary(sick.DeviceId.Value, w.Owner, IdentityDeviceStatus.Revoked),
        }, []);
        var reconcile = new ReconcileDevices(w.Runs, queries, w.Terminator());

        var first = await reconcile.ExecuteAsync(default);
        var second = await reconcile.ExecuteAsync(default);

        Assert.Equal(RunState.Planning, healthy.State);
        Assert.Equal(RunState.Cancelled, sick.State);
        Assert.Equal(1, first.Cut);
        Assert.Equal(0, second.Cut);
        Assert.Single(w.Events.Published);
        Assert.Single(w.Audit.Records);
    }

    [Fact]
    public async Task Reconcile_asks_Identity_once_per_Device_and_goes_on_when_one_Device_fails()
    {
        var w = new JobWorld();
        var broken = Guid.NewGuid();
        Active(w, broken, w.Owner, "A");
        Active(w, broken, w.Owner, "B");
        var fine = Active(w, w.DeviceId, w.Owner, "C");
        var (queries, f) = Identity(new() { [w.DeviceId] = Summary(w.DeviceId, w.Owner, IdentityDeviceStatus.Revoked) }, []);
        f.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
            (Guid)a[0]! == broken ? throw new InvalidOperationException("identity down") : Summary(w.DeviceId, w.Owner, IdentityDeviceStatus.Revoked);

        var result = await new ReconcileDevices(w.Runs, queries, w.Terminator()).ExecuteAsync(default);

        Assert.Equal(RunState.Cancelled, fine.State);
        Assert.Equal(1, result.Errors);
        Assert.Equal(2, result.Devices);
        Assert.Equal(2, f.Calls.Count(c => c == nameof(IIdentityQueries.GetDeviceSummaryAsync)));
    }

    // ---- maintenance record ----

    private sealed class StubLock(bool free) : IBackupMaintenanceLock
    {
        public List<BackupMaintenanceKind> Asked { get; } = [];
        public bool Released { get; private set; }

        public Task<IAsyncDisposable?> TryAcquireAsync(BackupMaintenanceKind kind, CancellationToken ct)
        {
            Asked.Add(kind);
            return Task.FromResult<IAsyncDisposable?>(free ? new Handle(this) : null);
        }

        private sealed class Handle(StubLock owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() { owner.Released = true; return ValueTask.CompletedTask; }
        }
    }

    private sealed class MemoryMaintenanceRuns : IBackupMaintenanceRuns
    {
        public Task<IReadOnlyList<BackupMaintenanceRun>> ListLatestAsync(BackupMaintenanceKind? kind, int perKind, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<BackupMaintenanceRun>>([.. Stored.Where(r => kind is null || r.Kind == kind).OrderByDescending(r => r.StartedAt)]);
        public List<BackupMaintenanceRun> Stored { get; } = [];
        public int Orphans { get; set; }

        public Task<BackupMaintenanceRun> BeginAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct)
        {
            var run = new BackupMaintenanceRun { Id = Guid.NewGuid(), Kind = kind, StartedAt = now, Status = MaintenanceStatus.Running };
            Stored.Add(run);
            return Task.FromResult(run);
        }

        public Task EndAsync(Guid id, MaintenanceStatus status, string stats, DateTimeOffset now, CancellationToken ct)
        {
            var run = Stored.Single(r => r.Id == id);
            run.Status = status;
            run.Stats = stats;
            run.FinishedAt = now;
            return Task.CompletedTask;
        }

        public Task<int> CloseOrphansAsync(BackupMaintenanceKind kind, DateTimeOffset now, CancellationToken ct) => Task.FromResult(Orphans);
    }

    [Fact]
    public async Task Maintenance_records_a_succeeded_pass_with_its_stats_and_releases_the_lock()
    {
        var gate = new StubLock(true);
        var records = new MemoryMaintenanceRuns();
        var maintenance = new BackupMaintenance(gate, records, new FakeClock(JobWorld.Now));

        var outcome = await maintenance.RunAsync(BackupMaintenanceKind.ReconcileDevices,
            _ => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int> { ["cut"] = 2 }), default);

        Assert.Equal(MaintenanceOutcome.Succeeded, outcome);
        var record = Assert.Single(records.Stored);
        Assert.Equal((BackupMaintenanceKind.ReconcileDevices, MaintenanceStatus.Succeeded, JobWorld.Now), (record.Kind, record.Status, record.FinishedAt));
        Assert.Equal(2, JsonDocument.Parse(record.Stats).RootElement.GetProperty("cut").GetInt32());
        Assert.True(gate.Released);
    }

    [Fact]
    public async Task Maintenance_does_nothing_when_another_instance_holds_the_lock()
    {
        var gate = new StubLock(false);
        var records = new MemoryMaintenanceRuns();
        var ran = false;

        var outcome = await new BackupMaintenance(gate, records, new FakeClock(JobWorld.Now)).RunAsync(BackupMaintenanceKind.ReconcileDevices,
            _ => { ran = true; return Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>()); }, default);

        Assert.Equal(MaintenanceOutcome.Skipped, outcome);
        Assert.False(ran);
        Assert.Empty(records.Stored);
    }

    [Fact]
    public async Task Maintenance_records_a_failed_pass_with_a_stable_error_code_and_never_throws()
    {
        var gate = new StubLock(true);
        var records = new MemoryMaintenanceRuns();

        var outcome = await new BackupMaintenance(gate, records, new FakeClock(JobWorld.Now)).RunAsync(BackupMaintenanceKind.ReconcileDevices,
            _ => throw new InvalidOperationException("/secret/path"), default);

        Assert.Equal(MaintenanceOutcome.Failed, outcome);
        var record = Assert.Single(records.Stored);
        Assert.Equal(MaintenanceStatus.Failed, record.Status);
        Assert.Equal("maintenance_failed", JsonDocument.Parse(record.Stats).RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("secret", record.Stats);
        Assert.True(gate.Released);
    }
}
