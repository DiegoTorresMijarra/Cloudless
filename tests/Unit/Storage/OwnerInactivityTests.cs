using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0067 (storage.md 6.11): marks of Spaces whose owner is deactivated, with fakes.</summary>
public class OwnerInactivityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly OwnerInactivity _sut;
    private readonly PersonalSpaces _personal;

    public OwnerInactivityTests()
    {
        var settings = new FixedStorageSettings(new StorageSettingsSnapshot());
        _personal = new PersonalSpaces(_spaces, new FakeUnitOfWork(), new FakeUsageCounters(), new FakeUserQuotas(), _identity, settings, _audit, _events, _time);
        _sut = new OwnerInactivity(_spaces, new FakeUnitOfWork(), _identity, _personal, _audit, _time);
    }

    private Space AddSpace(string name, Guid owner, SpaceKind kind = SpaceKind.Shared)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), kind, new UserId(owner), null, null, 30, Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        return space;
    }

    [Fact]
    public async Task Deactivating_the_owner_marks_all_their_Spaces_and_audits_as_System()
    {
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        var mine = AddSpace("lucia", lucia.Id, SpaceKind.Personal);
        var trips = AddSpace("Viajes", lucia.Id);
        var other = AddSpace("Otro", pablo.Id);
        _identity.SetStatus(lucia.Id, IdentityUserStatus.Deactivated);

        await new UserDeactivatedHandler(_sut).HandleAsync(new UserDeactivated(lucia.Id, pablo.Id), default);

        Assert.Equal(Now, mine.OwnerInactiveSince);
        Assert.Equal(Now, trips.OwnerInactiveSince);
        Assert.Null(other.OwnerInactiveSince);
        Assert.Equal(2, _spaces.Updates);
        var marked = _audit.Records.Where(r => r.Action == StorageAuditActions.SpaceOwnerInactive).ToList();
        Assert.Equal(2, marked.Count);
        Assert.All(marked, r =>
        {
            Assert.Equal(AuditPrincipal.System, r.Principal);
            Assert.Equal("marked", r.Details!["state"]);
            Assert.Equal(lucia.Id.ToString(), r.Details["owner"]);
        });
    }

    [Fact]
    public async Task A_duplicated_deactivation_keeps_the_first_date_and_writes_nothing_more()
    {
        var lucia = _identity.Add("lucia");
        var trips = AddSpace("Viajes", lucia.Id);
        _identity.SetStatus(lucia.Id, IdentityUserStatus.Deactivated);
        var handler = new UserDeactivatedHandler(_sut);
        await handler.HandleAsync(new UserDeactivated(lucia.Id, lucia.Id), default);
        _time.Advance(TimeSpan.FromHours(1));
        var updates = _spaces.Updates;
        var records = _audit.Records.Count;

        await handler.HandleAsync(new UserDeactivated(lucia.Id, lucia.Id), default);

        Assert.Equal(Now, trips.OwnerInactiveSince);
        Assert.Equal(updates, _spaces.Updates);
        Assert.Equal(records, _audit.Records.Count);
    }

    [Fact]
    public async Task A_stale_deactivation_event_of_an_active_user_marks_nothing()
    {
        var lucia = _identity.Add("lucia");
        var trips = AddSpace("Viajes", lucia.Id);

        await new UserDeactivatedHandler(_sut).HandleAsync(new UserDeactivated(lucia.Id, lucia.Id), default);

        Assert.Null(trips.OwnerInactiveSince);
    }

    [Fact]
    public async Task Reactivating_clears_the_marks_idempotently()
    {
        var lucia = _identity.Add("lucia");
        var mine = AddSpace("lucia", lucia.Id, SpaceKind.Personal);
        var trips = AddSpace("Viajes", lucia.Id);
        mine.MarkOwnerInactive(Now);
        trips.MarkOwnerInactive(Now);
        var handler = new UserReactivatedHandler(_sut);

        await handler.HandleAsync(new UserReactivated(lucia.Id), default);
        await handler.HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.Null(mine.OwnerInactiveSince);
        Assert.Null(trips.OwnerInactiveSince);
        Assert.Equal(2, _spaces.Spaces.Count);
        Assert.Equal(2, _spaces.Updates);
        var cleared = _audit.Records.Where(r => r.Action == StorageAuditActions.SpaceOwnerInactive).ToList();
        Assert.Equal(2, cleared.Count);
        Assert.All(cleared, r =>
        {
            Assert.Equal("cleared", r.Details!["state"]);
            Assert.Equal(lucia.Id.ToString(), r.Details["owner"]);
        });
    }

    [Fact]
    public async Task Reactivating_creates_the_personal_Space_if_it_is_missing()
    {
        var lucia = _identity.Add("lucia");

        await new UserReactivatedHandler(_sut).HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(lucia.Id), default));
    }

    [Fact]
    public async Task A_stale_reactivation_event_of_a_deactivated_user_clears_nothing_and_creates_nothing()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var trips = AddSpace("Viajes", lucia.Id);
        trips.MarkOwnerInactive(Now);

        await new UserReactivatedHandler(_sut).HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.Equal(Now, trips.OwnerInactiveSince);
        Assert.Single(_spaces.Spaces);
    }

    [Fact]
    public async Task Reconciliation_marks_Spaces_of_deactivated_owners_and_clears_those_of_active_ones()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var pablo = _identity.Add("pablo");
        var trips = AddSpace("Viajes", lucia.Id);
        var stale = AddSpace("Pablo", pablo.Id);
        stale.MarkOwnerInactive(Now);

        var changed = await _sut.ReconcileAsync(default);

        Assert.Equal(2, changed);
        Assert.NotNull(trips.OwnerInactiveSince);
        Assert.Null(stale.OwnerInactiveSince);
        Assert.Equal(0, await _sut.ReconcileAsync(default));
        Assert.Equal(2, _spaces.Updates);
    }

    [Fact]
    public async Task A_reactivation_that_overtakes_the_deactivation_handler_leaves_no_mark_on_an_active_user()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var trips = AddSpace("Viajes", lucia.Id);
        var reads = 0;
        _identity.OnGetUser = id =>
        {
            if (++reads == 2) // the handler read Deactivated; by the time it looks again the user is Active
                _identity.SetStatus(id, IdentityUserStatus.Active);
        };

        await _sut.MarkAsync(lucia.Id, default);

        Assert.Null(trips.OwnerInactiveSince);
    }

    [Fact]
    public async Task A_deactivation_that_overtakes_the_reactivation_handler_leaves_the_mark_on_a_deactivated_user()
    {
        var lucia = _identity.Add("lucia");
        var trips = AddSpace("Viajes", lucia.Id);
        trips.MarkOwnerInactive(Now);
        var reads = 0;
        _identity.OnGetUser = id =>
        {
            if (++reads == 2)
                _identity.SetStatus(id, IdentityUserStatus.Deactivated);
        };

        await _sut.ClearAsync(lucia.Id, default);

        Assert.NotNull(trips.OwnerInactiveSince);
    }

    [Fact]
    public async Task A_concurrency_failure_is_retried_and_audited_once()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var trips = AddSpace("Viajes", lucia.Id);
        var failed = false;
        _spaces.UpdateFault = _ =>
        {
            if (failed) return null;
            failed = true;
            return new StorageConcurrencyException("xmin");
        };

        await _sut.MarkAsync(lucia.Id, default);

        Assert.NotNull(_spaces.Spaces[trips.Id].OwnerInactiveSince);
        Assert.Equal(1, _spaces.Updates);
        Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.SpaceOwnerInactive);
    }

    [Fact]
    public async Task A_Space_reassigned_between_the_listing_and_its_reading_is_left_alone()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var pablo = _identity.Add("pablo");
        var trips = AddSpace("Viajes", lucia.Id);
        _spaces.OnGet = _ => trips.ChangeOwner(new UserId(pablo.Id), Now);

        await _sut.MarkAsync(lucia.Id, default);

        Assert.Null(trips.OwnerInactiveSince);
        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_audit.Records);
    }

    [Fact]
    public async Task A_Space_that_fails_is_recorded_and_the_others_are_still_marked()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var broken = AddSpace("Roto", lucia.Id);
        var fine = AddSpace("Viajes", lucia.Id);
        _spaces.UpdateFault = s => s.Id == broken.Id ? new InvalidOperationException("boom") : null;

        await _sut.MarkAsync(lucia.Id, default);

        Assert.Null(_spaces.Spaces[broken.Id].OwnerInactiveSince); // the failed write persisted nothing
        Assert.NotNull(_spaces.Spaces[fine.Id].OwnerInactiveSince);
        Assert.Contains(_audit.Records, r => r.Outcome == AuditOutcome.Failed && r.TargetId == broken.Id.Value);
    }

    [Fact]
    public async Task The_personal_Space_is_ensured_on_reactivation_even_if_clearing_a_mark_fails()
    {
        var lucia = _identity.Add("lucia");
        var trips = AddSpace("Viajes", lucia.Id);
        trips.MarkOwnerInactive(Now);
        _spaces.UpdateFault = _ => new InvalidOperationException("boom");

        await new UserReactivatedHandler(_sut).HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(lucia.Id), default));
    }
}
