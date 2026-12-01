using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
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
        _sut = new OwnerInactivity(_spaces, new FakeUnitOfWork(), _identity, _audit, _time);
        _personal = new PersonalSpaces(_spaces, new FakeUnitOfWork(), new FakeUsageCounters(), new FakeUserQuotas(), _identity, settings, _audit, _events, _time);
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
        Assert.Equal(2, _audit.Records.Count(r => r.Action == StorageAuditActions.SpaceOwnerInactive && r.Principal == AuditPrincipal.System));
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
        var handler = new UserReactivatedHandler(_sut, _personal);

        await handler.HandleAsync(new UserReactivated(lucia.Id), default);
        await handler.HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.Null(mine.OwnerInactiveSince);
        Assert.Null(trips.OwnerInactiveSince);
        Assert.Equal(2, _spaces.Spaces.Count);
    }

    [Fact]
    public async Task Reactivating_creates_the_personal_Space_if_it_is_missing()
    {
        var lucia = _identity.Add("lucia");

        await new UserReactivatedHandler(_sut, _personal).HandleAsync(new UserReactivated(lucia.Id), default);

        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(lucia.Id), default));
    }

    [Fact]
    public async Task A_stale_reactivation_event_of_a_deactivated_user_clears_nothing_and_creates_nothing()
    {
        var lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        var trips = AddSpace("Viajes", lucia.Id);
        trips.MarkOwnerInactive(Now);

        await new UserReactivatedHandler(_sut, _personal).HandleAsync(new UserReactivated(lucia.Id), default);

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
    }
}
