using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Backup.Jobs;

/// <summary>Issue 0149 (backup.md 14.1), application layer (ADR-0017): the join of the active reservations with their Runs and who may read it.</summary>
public sealed class ActiveReservationsTests
{
    private const long Gb = 1_000_000_000;

    private sealed class Rig
    {
        public JobWorld World { get; } = new();
        public List<ActiveQuotaReservationDetail> Reservations { get; } = [];
        public List<(Guid? Space, Guid? User)> Reads { get; } = [];
        public CurrentPrincipal Superadmin { get; } = new(PrincipalType.User, Guid.NewGuid(), Guid.NewGuid(), GlobalRole.Superadmin, null, Guid.NewGuid(), SessionKind.Pwa);

        public ListActiveReservations UseCase()
        {
            var (storage, s) = Fake<IStorageQueries>.Create();
            s.Members[nameof(IStorageQueries.ListActiveQuotaReservationsByScopeAsync)] = a =>
            {
                Reads.Add(((Guid?)a[0], (Guid?)a[1]));
                return (IReadOnlyList<ActiveQuotaReservationDetail>)Reservations;
            };
            var (identity, i) = Fake<IIdentityQueries>.Create();
            i.Members[nameof(IIdentityQueries.GetDeviceSummaryAsync)] = a =>
                (Guid)a[0]! == World.DeviceId ? new IdentityDeviceSummary(World.DeviceId, World.Owner, "Móvil de Lucía", IdentityDevicePlatform.Android, IdentityDeviceStatus.Active, null) : null;
            i.Members[nameof(IIdentityQueries.GetUserSummaryAsync)] = a =>
                (Guid)a[0]! == World.Owner ? new IdentityUserSummary(World.Owner, "lucia", "Lucía", GlobalRole.User, IdentityUserStatus.Active, null) : null;
            return new ListActiveReservations(storage, World.Runs, World.Jobs, identity, World.Audit, World.Clock);
        }

        public async Task<BackupRun> RunAsync(string job, DateTimeOffset startedAt)
        {
            var stored = await World.StoredJobAsync(job);
            var run = BackupRun.Open(BackupRunId.New(), stored, RunTrigger.Manual, 1, startedAt);
            World.Runs.Stored.Add(run);
            return run;
        }

        public void Reserve(Guid holder, long remaining, string space = "Lucía", string holderKind = "BackupRun") => Reservations.Add(new(
            Guid.NewGuid(), holderKind, holder, World.Space, space, World.Owner, remaining + Gb, remaining, JobWorld.Now.AddHours(24)));

        public Task<JobOutcome<ActiveReservationsView>> ListAsync(CurrentPrincipal? principal = null, Guid? space = null, Guid? user = null) =>
            UseCase().ExecuteAsync(principal ?? Superadmin, space, user, "10.0.0.1", default);
    }

    [Fact]
    public async Task Each_reservation_is_joined_with_its_Run_sorted_by_remaining_bytes_and_totalled()
    {
        var rig = new Rig();
        var small = await rig.RunAsync("Fotos", JobWorld.Now.AddHours(-2));
        small.TouchActivity(JobWorld.Now.AddHours(-1));
        var large = await rig.RunAsync("Docs", JobWorld.Now.AddMinutes(-30));
        rig.Reserve(small.Id.Value, 1 * Gb);
        rig.Reserve(large.Id.Value, 3 * Gb, "Fotos familia");
        rig.Reserve(Guid.NewGuid(), 9 * Gb, holderKind: "SomethingElse"); // only Runs are listed

        var result = await rig.ListAsync();

        Assert.True(result.IsOk, result.Code);
        Assert.Equal([large.Id.Value, small.Id.Value], result.Value!.Items.Select(i => i.RunId));
        Assert.Equal(4 * Gb, result.Value.Totals.RemainingBytes);
        var item = result.Value.Items[1];
        var job = rig.World.Jobs.Stored.Single(j => j.Id == small.JobId);
        Assert.Equal((job.Id.Value, "Fotos"), (item.JobId, item.JobName));
        Assert.Equal((rig.World.DeviceId, "Móvil de Lucía"), (item.DeviceId, item.DeviceName));
        Assert.Equal((rig.World.Owner, "lucia"), (item.UserId, item.UserName));
        Assert.Equal((rig.World.Space, "Lucía"), (item.SpaceId, item.SpaceName));
        Assert.Equal("planning", item.RunState);
        Assert.Equal((JobWorld.Now.AddHours(-2), JobWorld.Now.AddHours(-1)), (item.StartedAt, item.LastActivityAt));
        Assert.Equal((2 * Gb, 1 * Gb, JobWorld.Now.AddHours(24)), (item.ReservedBytes, item.RemainingBytes, item.ExpiresAt));
    }

    [Fact]
    public async Task A_reservation_whose_Run_has_finished_or_does_not_exist_is_orphan()
    {
        var rig = new Rig();
        var finished = await rig.RunAsync("Fotos", JobWorld.Now.AddHours(-2));
        finished.Cancel(EndReasons.UserStopped, JobWorld.Now.AddHours(-1));
        var missing = Guid.NewGuid();
        rig.Reserve(finished.Id.Value, 2 * Gb);
        rig.Reserve(missing, 1 * Gb);

        var result = await rig.ListAsync();

        Assert.True(result.IsOk, result.Code);
        Assert.Equal([finished.Id.Value, missing], result.Value!.Items.Select(i => i.RunId));
        Assert.All(result.Value.Items, i => Assert.Equal("orphan", i.RunState));
        Assert.Equal("Fotos", result.Value.Items[0].JobName);
        var gone = result.Value.Items[1];
        Assert.Null(gone.JobId);
        Assert.Null(gone.JobName);
        Assert.Null(gone.DeviceId);
        Assert.Null(gone.DeviceName);
        Assert.Null(gone.StartedAt);
        Assert.Null(gone.LastActivityAt);
        Assert.Equal((rig.World.Owner, "lucia", "Lucía"), (gone.UserId, gone.UserName, gone.SpaceName));
        Assert.Equal(3 * Gb, result.Value.Totals.RemainingBytes);
    }

    [Fact]
    public async Task The_filter_goes_to_Storage()
    {
        var rig = new Rig();
        var space = Guid.NewGuid();
        var user = Guid.NewGuid();

        await rig.ListAsync(space: space);
        await rig.ListAsync(user: user);
        await rig.ListAsync();

        Assert.Equal([(space, null), (null, user), (null, null)], rig.Reads);
    }

    [Fact]
    public async Task Both_filters_are_invalid_query()
    {
        var rig = new Rig();

        var result = await rig.ListAsync(space: Guid.NewGuid(), user: Guid.NewGuid());

        Assert.Equal("invalid_query", result.Code);
        Assert.Empty(rig.Reads);
    }

    [Theory]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.User)]
    public async Task Only_the_superadmin_may_read_them_and_the_denial_is_audited(GlobalRole role)
    {
        var rig = new Rig();
        var principal = rig.Superadmin with { Role = role };

        // The permission comes before the validation of the query.
        var result = await rig.ListAsync(principal, space: Guid.NewGuid(), user: Guid.NewGuid());

        Assert.Equal("superadmin_required", result.Code);
        Assert.Empty(rig.Reads);
        var record = Assert.Single(rig.World.Audit.Records);
        Assert.Equal("backup.access.denied", record.Action);
        Assert.Equal(DeviceCloud.Audit.Contracts.AuditOutcome.Denied, record.Outcome);
        Assert.Equal("superadmin_required", record.Details!["reason"]);
        Assert.Equal("reservations.list", record.Details["operation"]);
    }

    [Fact]
    public async Task Reading_is_not_audited()
    {
        var rig = new Rig();
        rig.Reserve(Guid.NewGuid(), Gb);

        var result = await rig.ListAsync();

        Assert.Single(result.Value!.Items);
        Assert.Empty(rig.World.Audit.Records);
    }
}
