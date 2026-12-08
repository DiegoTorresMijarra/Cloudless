using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0051 (storage.md 2.1, 6.13): the personal Space of every user, by event and by reconciliation.</summary>
public class PersonalSpaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeUsageCounters _usage = new();
    private readonly FakeUserQuotas _quotas = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly PersonalSpaces _sut;
    private readonly SpaceUseCases _admin;

    public PersonalSpaceTests() : this(new StorageSettingsSnapshot { DefaultUserQuotaBytes = 5_000 })
    {
    }

    private PersonalSpaceTests(StorageSettingsSnapshot settings)
    {
        var time = new FakeTimeProvider(Now);
        var authorization = new FakeAuthorization(_spaces);
        _sut = new PersonalSpaces(_spaces, new FakeUnitOfWork(), _usage, _quotas, _identity, new FixedStorageSettings(settings), _audit, _events, time);
        _admin = new SpaceUseCases(_spaces, new FakeUnitOfWork(), _usage, _identity, new StorageAdministrationGate(new FakeAdministrationScope()), new FixedStorageSettings(settings), authorization,
            new NodeAccessGuard(authorization, _audit, time), _audit, _events, time);
    }

    [Fact]
    public async Task A_new_user_gets_a_personal_Space_named_like_them_without_quota_and_a_UserQuota()
    {
        var lucia = _identity.Add("lucia");

        var space = await _sut.EnsureAsync(lucia.Id, default);

        Assert.NotNull(space);
        Assert.Equal("lucia", space.Name.Value);
        Assert.Equal(SpaceKind.Personal, space.Kind);
        Assert.Null(space.QuotaBytes);
        Assert.Null(space.CreatedByUserId);
        Assert.Equal(30, space.TrashDays);
        Assert.Equal(10, space.Versioning.MaxVersions);
        Assert.Equal(5_000, _quotas.Quotas[new UserId(lucia.Id)].QuotaBytes);
        Assert.Equal(0, _usage.Used[UsageScope.ForSpace(space.Id)]);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.PersonalSpaceCreated, record.Action);
        Assert.Equal(AuditPrincipal.System, record.Principal);
        var created = Assert.IsType<SpaceCreated>(Assert.Single(_events.Published));
        Assert.Equal("personal", created.Kind);
    }

    [Fact]
    public async Task A_duplicated_event_creates_one_Space_and_does_not_touch_an_edited_UserQuota()
    {
        var lucia = _identity.Add("lucia");
        var handler = new UserCreatedHandler(_sut);
        await handler.HandleAsync(new UserCreated(lucia.Id, GlobalRole.User, null), default);
        _quotas.Quotas[new UserId(lucia.Id)] = new UserQuota(new UserId(lucia.Id), 99);

        await handler.HandleAsync(new UserCreated(lucia.Id, GlobalRole.User, null), default);

        Assert.Single(_spaces.Spaces);
        Assert.Single(_audit.Records);
        Assert.Equal(99, _quotas.Quotas[new UserId(lucia.Id)].QuotaBytes);
    }

    [Fact]
    public async Task A_shared_Space_with_the_same_name_makes_the_personal_one_use_a_suffix_and_further_clashes_count_up()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        await _admin.CreateAsync(new CurrentPrincipal(PrincipalType.User, root.Id, root.Id, root.Role, null, Guid.NewGuid(), SessionKind.Pwa),
            new CreateSpaceCommand("lucia", lucia.Id), null, default);
        await _admin.CreateAsync(new CurrentPrincipal(PrincipalType.User, root.Id, root.Id, root.Role, null, Guid.NewGuid(), SessionKind.Pwa),
            new CreateSpaceCommand("lucia-personal", lucia.Id), null, default);

        var space = await _sut.EnsureAsync(lucia.Id, default);

        Assert.Equal("lucia-personal-2", space!.Name.Value);
    }

    [Fact]
    public async Task A_shared_Space_named_like_the_user_gets_lucia_personal()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        await _admin.CreateAsync(new CurrentPrincipal(PrincipalType.User, root.Id, root.Id, root.Role, null, Guid.NewGuid(), SessionKind.Pwa),
            new CreateSpaceCommand("Lucia", lucia.Id), null, default);

        Assert.Equal("lucia-personal", (await _sut.EnsureAsync(lucia.Id, default))!.Name.Value);
    }

    [Fact]
    public async Task An_unknown_user_gets_nothing()
    {
        Assert.Null(await _sut.EnsureAsync(Guid.NewGuid(), default));
        Assert.Empty(_spaces.Spaces);
    }

    [Fact]
    public async Task The_owner_of_a_personal_Space_cannot_change()
    {
        var root = _identity.Add("root", GlobalRole.Superadmin);
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        var space = (await _sut.EnsureAsync(lucia.Id, default))!;
        var principal = new CurrentPrincipal(PrincipalType.User, root.Id, root.Id, root.Role, null, Guid.NewGuid(), SessionKind.Pwa);

        var error = await Assert.ThrowsAsync<SpaceException>(() => _admin.ChangeOwnerAsync(principal, space.Id.Value, pablo.Id, null, default));

        Assert.Equal("personal_space_owner_fixed", error.Code);
    }

    [Fact]
    public async Task Reconciliation_creates_the_missing_Spaces_of_Active_and_PendingActivation_users_only()
    {
        var active = _identity.Add("active");
        var pending = _identity.Add("pending", status: IdentityUserStatus.PendingActivation);
        var deactivated = _identity.Add("off", status: IdentityUserStatus.Deactivated);
        var has = _identity.Add("has");
        await _sut.EnsureAsync(has.Id, default);

        var created = await _sut.ReconcileAsync(default);

        Assert.Equal(2, created);
        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(active.Id), default));
        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(pending.Id), default));
        Assert.Null(await _spaces.FindPersonalAsync(new UserId(deactivated.Id), default));
        Assert.Equal(0, await _sut.ReconcileAsync(default));
    }

    [Fact]
    public async Task Reactivating_a_user_makes_the_next_reconciliation_create_a_new_Space()
    {
        var lucia = _identity.Add("lucia");
        var first = (await _sut.EnsureAsync(lucia.Id, default))!;
        _identity.SetStatus(lucia.Id, IdentityUserStatus.Deactivated);
        await _spaces.RemoveAsync(first.Id, default);
        Assert.Equal(0, await _sut.ReconcileAsync(default));

        _identity.SetStatus(lucia.Id, IdentityUserStatus.Active);

        Assert.Equal(1, await _sut.ReconcileAsync(default));
        Assert.NotEqual(first.Id, (await _spaces.FindPersonalAsync(new UserId(lucia.Id), default))!.Id);
    }

    [Fact]
    public async Task A_user_deactivated_during_the_reconciliation_is_skipped_thanks_to_the_reread()
    {
        var lucia = _identity.Add("lucia");
        var pablo = _identity.Add("pablo");
        _identity.OnGetUser = id =>
        {
            if (id == lucia.Id) _identity.SetStatus(lucia.Id, IdentityUserStatus.Deactivated);
        };

        var created = await _sut.ReconcileAsync(default);

        Assert.Equal(1, created);
        Assert.Null(await _spaces.FindPersonalAsync(new UserId(lucia.Id), default));
        Assert.NotNull(await _spaces.FindPersonalAsync(new UserId(pablo.Id), default));
    }
}
