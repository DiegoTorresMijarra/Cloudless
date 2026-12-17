using Xunit;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DomainUserId = DeviceCloud.Backup.Domain.UserId;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0125: detection of overdue Jobs (backup.md 6.9 and 6.12, Q78).</summary>
public sealed class DetectOverdueJobsTests
{
    private static readonly DateTimeOffset Now = JobWorld.Now;

    private sealed class Rig
    {
        public MemoryJobs Jobs { get; } = new();
        public RecordingEvents Events { get; } = new();
        public RecordingDeviceLock Lock { get; } = new();
        public FakeClock Clock { get; } = new(Now);
        public Dictionary<Guid, IdentityDeviceStatus?> Devices { get; } = [];
        public Fake<IIdentityQueries> Identity { get; }
        public int Factor { get; set; } = 3;
        public Func<BackupJob, bool>? FailUpdateOf { get; set; }
        private readonly IIdentityQueries identity;

        public Rig()
        {
            (identity, Identity) = Fake<IIdentityQueries>.Create();
            Identity.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
                Devices.TryGetValue((Guid)a[0]!, out var status) && status is { } st
                    ? new IdentityDeviceSummary((Guid)a[0]!, Guid.NewGuid(), "Móvil", IdentityDevicePlatform.Android, st, null)
                    : null;
        }

        public BackupJob Add(Schedule? schedule = null, DateTimeOffset? createdAt = null, DateTimeOffset? lastSuccess = null, Guid? device = null, bool enabled = true,
            IdentityDeviceStatus? status = IdentityDeviceStatus.Active)
        {
            var d = device ?? Guid.NewGuid();
            Devices[d] = status;
            var owner = new DomainUserId(Guid.NewGuid());
            var job = BackupJob.Create(new NewBackupJob(BackupJobId.New(), new DeviceId(d), owner, "DCIM", "DCIM", new SpaceId(Guid.NewGuid()),
                new NodeId(Guid.NewGuid()), new NodeId(Guid.NewGuid()), schedule ?? Schedule.Interval(60, "Europe/Madrid"), DeleteMode.Keep, JobFilters.None,
                [JobSource.Create("DCIM", "DCIM", "/storage/emulated/0/DCIM")], true, owner, createdAt ?? Now.AddDays(-10)));
            if (lastSuccess is { } ok) job.RecordSuccessfulRun(ok);
            if (!enabled) job.Disable(owner, Now.AddDays(-9));
            Jobs.Stored.Add(job);
            return job;
        }

        public Task<DetectOverdueResult> RunAsync(CancellationToken ct = default) =>
            new DetectOverdueJobs(Jobs, new InlineUnitOfWork(), Lock, identity, Events, new FixedSettings(Factor), Clock).ExecuteAsync(ct);

        public BackupJobOverdue[] Overdue => [.. Events.Published.OfType<BackupJobOverdue>()];
    }

    private sealed class FixedSettings(int factor) : IBackupSettings
    {
        public BackupSettingsSnapshot Current { get; } = new() { OverdueFactor = factor };
    }

    [Fact]
    public async Task A_Job_with_the_last_success_four_hours_ago_is_marked_and_published_once()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddHours(-4));

        var result = await rig.RunAsync();

        Assert.Equal(new DetectOverdueResult(1, 1, 0), result);
        Assert.Equal(Now, job.OverdueSince);
        var e = Assert.Single(rig.Overdue);
        Assert.Equal(job.Id.Value, e.JobId);
        Assert.Equal(job.DeviceId.Value, e.DeviceId);
        Assert.Equal(job.OwnerUserId.Value, e.UserId);
        Assert.Equal(Now.AddHours(-4), e.LastSuccessfulRunAt);
        Assert.Equal(Now, e.OverdueSince);
        Assert.Contains(job.DeviceId, rig.Lock.Taken);
    }

    [Fact]
    public async Task A_second_pass_does_not_publish_again_nor_move_the_start_of_the_episode()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddHours(-4));
        await rig.RunAsync();
        rig.Clock.Advance(TimeSpan.FromHours(1));

        var result = await rig.RunAsync();

        Assert.Equal(0, result.Marked);
        Assert.Single(rig.Overdue);
        Assert.Equal(Now, job.OverdueSince);
    }

    [Fact]
    public async Task After_a_correct_run_clears_the_episode_a_new_one_publishes_again()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddHours(-4));
        await rig.RunAsync();
        job.RecordSuccessfulRun(Now.AddMinutes(30));
        Assert.Null(job.OverdueSince);
        rig.Clock.Advance(TimeSpan.FromHours(5));

        await rig.RunAsync();

        Assert.Equal(2, rig.Overdue.Length);
        Assert.Equal(Now.AddHours(5), job.OverdueSince);
        Assert.Equal(Now.AddMinutes(30), rig.Overdue[1].LastSuccessfulRunAt);
    }

    [Fact]
    public async Task The_limit_is_strict_three_intervals_is_not_overdue_and_one_minute_more_is()
    {
        var rig = new Rig();
        var edge = rig.Add(lastSuccess: Now.AddHours(-3));
        var past = rig.Add(lastSuccess: Now.AddHours(-3).AddMinutes(-1));

        await rig.RunAsync();

        Assert.Null(edge.OverdueSince);
        Assert.Equal(Now, past.OverdueSince);
        Assert.Equal(past.Id.Value, Assert.Single(rig.Overdue).JobId);
    }

    [Fact]
    public async Task The_factor_is_a_setting()
    {
        var rig = new Rig { Factor = 5 };
        var job = rig.Add(lastSuccess: Now.AddHours(-4));

        await rig.RunAsync();
        Assert.Null(job.OverdueSince);

        rig.Clock.Advance(TimeSpan.FromHours(2));
        await rig.RunAsync();
        Assert.Equal(Now.AddHours(2), job.OverdueSince);
    }

    [Fact]
    public async Task A_daily_cron_is_not_overdue_after_two_days_and_is_after_three_days_and_an_hour()
    {
        var rig = new Rig();
        var job = rig.Add(Schedule.Cron("0 3 * * *", "Europe/Madrid"), lastSuccess: Now.AddDays(-2));

        await rig.RunAsync();
        Assert.Null(job.OverdueSince);
        Assert.Empty(rig.Overdue);

        rig.Clock.Advance(TimeSpan.FromDays(1).Add(TimeSpan.FromHours(1)));
        await rig.RunAsync();
        Assert.Equal(Now.AddDays(1).AddHours(1), job.OverdueSince);
        Assert.Single(rig.Overdue);
    }

    [Fact]
    public async Task A_Job_that_never_ran_counts_from_its_creation()
    {
        var rig = new Rig();
        var recent = rig.Add(createdAt: Now.AddHours(-2));
        var old = rig.Add(createdAt: Now.AddHours(-5));

        await rig.RunAsync();

        Assert.Null(recent.OverdueSince);
        Assert.Equal(Now, old.OverdueSince);
        Assert.Null(Assert.Single(rig.Overdue).LastSuccessfulRunAt);
    }

    [Fact]
    public async Task A_recently_enabled_Job_counts_from_its_activation()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddDays(-2));
        job.Disable(job.OwnerUserId, Now.AddMinutes(-90));
        job.Enable(job.OwnerUserId, Now.AddMinutes(-60));
        Assert.Equal(Now.AddMinutes(-60), job.LastEnabledAt);

        await rig.RunAsync();

        Assert.Null(job.OverdueSince);
        Assert.Empty(rig.Overdue);
    }

    [Fact]
    public async Task Disabled_and_deleted_Jobs_publish_nothing()
    {
        var rig = new Rig();
        var disabled = rig.Add(lastSuccess: Now.AddDays(-2), enabled: false);
        var deleted = rig.Add(lastSuccess: Now.AddDays(-2));
        deleted.Delete(deleted.OwnerUserId, Now.AddDays(-1));

        await rig.RunAsync();

        Assert.Null(disabled.OverdueSince);
        Assert.Null(deleted.OverdueSince);
        Assert.Empty(rig.Overdue);
    }

    [Theory]
    [InlineData(IdentityDeviceStatus.Revoked)]
    [InlineData(IdentityDeviceStatus.RelinkRequired)]
    [InlineData(null)]
    public async Task Jobs_of_a_Device_that_is_not_Active_publish_nothing(IdentityDeviceStatus? status)
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddDays(-2), status: status);

        var result = await rig.RunAsync();

        Assert.Null(job.OverdueSince);
        Assert.Empty(rig.Overdue);
        Assert.Equal(0, result.Errors);
    }

    [Fact]
    public async Task Identity_is_asked_once_per_Device()
    {
        var rig = new Rig();
        var device = Guid.NewGuid();
        rig.Add(lastSuccess: Now.AddDays(-2), device: device);
        rig.Add(lastSuccess: Now.AddDays(-2), device: device);
        rig.Add(lastSuccess: Now.AddDays(-2));

        var result = await rig.RunAsync();

        Assert.Equal(2, rig.Identity.Calls.Count(c => c == nameof(IIdentityQueries.GetDeviceSummaryAsync)));
        Assert.Equal(3, result.Marked);
        Assert.Equal(3, rig.Overdue.Length);
    }

    [Fact]
    public async Task A_Job_that_stopped_being_overdue_before_the_lock_is_not_marked()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddHours(-4));
        // the Run completes between the listing and the lock of the Device
        rig.Lock.OnAcquire = _ => job.RecordSuccessfulRun(Now);

        var result = await rig.RunAsync();

        Assert.Equal(0, result.Marked);
        Assert.Null(job.OverdueSince);
        Assert.Empty(rig.Overdue);
    }

    [Fact]
    public async Task A_failure_with_one_Job_is_counted_and_the_pass_goes_on()
    {
        var rig = new Rig();
        var bad = rig.Add(lastSuccess: Now.AddDays(-2));
        var good = rig.Add(lastSuccess: Now.AddDays(-2));
        rig.Lock.OnAcquire = d => { if (d == bad.DeviceId) throw new InvalidOperationException("boom"); };

        var result = await rig.RunAsync();

        Assert.Equal(new DetectOverdueResult(2, 1, 1), result);
        Assert.Equal(good.Id.Value, Assert.Single(rig.Overdue).JobId);
    }

    [Fact]
    public async Task A_cancellation_of_the_caller_ends_the_pass()
    {
        var rig = new Rig();
        rig.Add(lastSuccess: Now.AddDays(-2));
        using var cts = new CancellationTokenSource();
        rig.Lock.OnAcquire = _ => cts.Cancel();
        rig.Lock.ThrowIfCancelled = cts;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.RunAsync(cts.Token));
    }

    [Fact]
    public void The_view_of_a_Job_carries_the_start_of_the_overdue_episode()
    {
        var rig = new Rig();
        var job = rig.Add(lastSuccess: Now.AddHours(-4));
        Assert.Null(JobView.Of(job, "/Device", false, null).OverdueSince);

        job.MarkOverdue(Now);

        Assert.Equal(Now, JobView.Of(job, "/Device", false, null).OverdueSince);
    }
}
