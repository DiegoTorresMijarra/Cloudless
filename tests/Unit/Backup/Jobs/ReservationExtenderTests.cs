using Xunit;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0123: the single reservation-extension rule of backup.md 6.12 for the activity of a Run.</summary>
public sealed class ReservationExtenderTests
{
    private static readonly TimeSpan Horizon = TimeSpan.FromHours(6) + TimeSpan.FromHours(1);

    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public BackupRun Run { get; private set; } = null!;
        public Guid Reservation { get; } = Guid.NewGuid();
        public List<(Guid Id, DateTimeOffset ExpiresAt)> Extensions { get; } = [];
        public QuotaReservationExtendResult Answer { get; set; } = QuotaReservationExtendResult.Extended;
        public BackupReservationTracker Tracker { get; } = new();
        public ReservationExtender Extender { get; private set; } = null!;

        public async Task InitAsync()
        {
            var job = await World.StoredJobAsync();
            Run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, JobWorld.Now);
            Run.BeginClosing(JobWorld.Now);
            Run.BeginLinking(Reservation, 100, JobWorld.Now);
            World.Runs.Stored.Add(Run);
            var (ingestion, g) = Fake<IStorageIngestion>.Create();
            g.Members[nameof(IStorageIngestion.ExtendQuotaReservationAsync)] = a =>
            {
                Extensions.Add(((Guid)a[0]!, (DateTimeOffset)a[1]!));
                return Answer;
            };
            Extender = new ReservationExtender(ingestion, World.Settings, Tracker, World.Terminator(), World.Clock);
        }

        public Task<bool> CallAsync() =>
            Extender.ExtendAsync(Run.Id.Value, Run.QuotaReservationId, JobSupport.ActorOf(World.DevicePrincipal), "10.0.0.1", default);
    }

    private static async Task<Rig> NewAsync()
    {
        var rig = new Rig();
        await rig.InitAsync();
        return rig;
    }

    [Fact]
    public async Task First_call_of_a_run_sets_the_horizon_and_the_next_one_with_more_than_half_left_does_not()
    {
        // The first call of a Run always sets the horizon; the next ones only when less than half is left.
        var rig = await NewAsync();
        Assert.True(await rig.CallAsync());
        Assert.Single(rig.Extensions);
        rig.World.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.True(await rig.CallAsync());
        Assert.Single(rig.Extensions);
    }

    [Fact]
    public async Task More_than_half_left_after_the_interval_does_not_extend()
    {
        var rig = await NewAsync();
        await rig.CallAsync();
        rig.World.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.True(await rig.CallAsync());
        Assert.Single(rig.Extensions);
    }

    [Fact]
    public async Task Less_than_half_left_extends_to_now_plus_inactivity_timeout_plus_margin()
    {
        var rig = await NewAsync();
        await rig.CallAsync();
        rig.World.Clock.Advance(TimeSpan.FromHours(4));
        var now = rig.World.Clock.GetUtcNow();
        Assert.True(await rig.CallAsync());
        Assert.Equal(2, rig.Extensions.Count);
        Assert.Equal(rig.Reservation, rig.Extensions[1].Id);
        Assert.Equal(now + Horizon, rig.Extensions[1].ExpiresAt);
    }

    [Fact]
    public async Task Two_calls_within_the_interval_extend_once()
    {
        var rig = await NewAsync();
        await rig.CallAsync();
        rig.World.Clock.Advance(TimeSpan.FromHours(4));
        await rig.CallAsync();
        rig.World.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await rig.CallAsync());
        Assert.Equal(2, rig.Extensions.Count);
    }

    [Fact]
    public async Task A_run_without_reservation_extends_nothing()
    {
        var rig = await NewAsync();
        Assert.True(await rig.Extender.ExtendAsync(rig.Run.Id.Value, null, JobSupport.ActorOf(rig.World.DevicePrincipal), null, default));
        Assert.Empty(rig.Extensions);
    }

    [Theory]
    [InlineData(QuotaReservationExtendResult.Released)]
    [InlineData(QuotaReservationExtendResult.NotFound)]
    public async Task A_reservation_that_is_gone_ends_the_run_with_reservation_released(QuotaReservationExtendResult answer)
    {
        var rig = await NewAsync();
        rig.Answer = answer;
        Assert.False(await rig.CallAsync());
        Assert.Equal(RunState.Abandoned, rig.Run.State);
        Assert.Equal(EndReasons.ReservationReleased, rig.Run.EndReason);
    }

    [Fact]
    public async Task A_failing_storage_is_best_effort()
    {
        var rig = new Rig();
        var job = await rig.World.StoredJobAsync();
        var run = BackupRun.Open(BackupRunId.New(), job, RunTrigger.Scheduled, 1, JobWorld.Now);
        var (ingestion, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ExtendQuotaReservationAsync)] = _ => throw new InvalidOperationException("storage down");
        var extender = new ReservationExtender(ingestion, rig.World.Settings, new BackupReservationTracker(), rig.World.Terminator(), rig.World.Clock);
        Assert.True(await extender.ExtendAsync(run.Id.Value, Guid.NewGuid(), JobSupport.ActorOf(rig.World.DevicePrincipal), null, default));
    }
}
