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

/// <summary>Issue 0069 (storage.md 6.11): reassignment of the Spaces of a deactivated user, with fakes of every port.</summary>
public class ReassignUserSpacesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeUsageCounters _usage = new();
    private readonly FakeUserQuotas _quotas = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeAdministrationScope Scope = new();
    private readonly ReassignUserSpaces _sut;
    private readonly PersonalSpaces _personal;
    private readonly IdentityUserSummary _root;
    private readonly IdentityUserSummary _lucia;
    private readonly IdentityUserSummary _pablo;

    public ReassignUserSpacesTests()
    {
        var settings = new FixedStorageSettings(new StorageSettingsSnapshot());
        _personal = new PersonalSpaces(_spaces, new FakeUnitOfWork(), _usage, _quotas, _identity, settings, _audit, _events, _time);
        _sut = new ReassignUserSpaces(_spaces, new FakeUnitOfWork(), _identity, new StorageAdministrationGate(Scope), Scope, _personal, _audit, _events, _time);
        _root = _identity.Add("root", GlobalRole.Superadmin);
        _lucia = _identity.Add("lucia", status: IdentityUserStatus.Deactivated);
        _pablo = _identity.Add("pablo");
    }

    private Space AddSpace(string name, Guid owner, SpaceKind kind = SpaceKind.Shared, bool inactive = true, SpaceState state = SpaceState.Active)
    {
        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), kind, new UserId(owner), null, null, 30, Now);
        if (inactive) space.MarkOwnerInactive(Now);
        var s = state == SpaceState.Active ? space : Space.Rehydrate(space.Id, space.Name, space.Kind, space.OwnerUserId, null, space.RootNodeId, null, 30, space.Versioning, state, space.OwnerInactiveSince, Now, Now);
        _spaces.Spaces[s.Id] = s;
        _spaces.Roots[s.Id] = root;
        return s;
    }

    private static CurrentPrincipal Principal(IdentityUserSummary user, SessionKind kind = SessionKind.Pwa) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), kind);

    private Task<IReadOnlyList<Guid>> Reassign(IdentityUserSummary by, Guid from, Guid to, SessionKind kind = SessionKind.Pwa) =>
        _sut.ReassignAsync(Principal(by, kind), from, to, "10.0.0.1", default);

    private static async Task<SpaceException> Fails(Func<Task> action) => await Assert.ThrowsAsync<SpaceException>(action);

    private void AssertNothingChanged(params Space[] spaces)
    {
        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_events.Published);
        Assert.DoesNotContain(_audit.Records, r => r.Action == StorageAuditActions.UserSpacesReassigned);
        Assert.All(spaces, s => Assert.Equal(_lucia.Id, s.OwnerUserId.Value));
    }

    // Escenario: reasignar
    [Fact]
    public async Task Reassigning_moves_every_Space_to_the_target_turns_the_personal_one_shared_and_clears_the_marks()
    {
        var personal = AddSpace("lucia", _lucia.Id, SpaceKind.Personal);
        var trips = AddSpace("Viajes", _lucia.Id);
        var other = AddSpace("Otro", _pablo.Id, inactive: false);

        var ids = await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Equal(new[] { personal.Id.Value, trips.Id.Value }.Order(), ids.Order());
        Assert.All(new[] { personal, trips }, s =>
        {
            var saved = _spaces.Spaces[s.Id];
            Assert.Equal(_pablo.Id, saved.OwnerUserId.Value);
            Assert.Equal(SpaceKind.Shared, saved.Kind);
            Assert.Null(saved.OwnerInactiveSince);
        });
        Assert.Equal("lucia", _spaces.Spaces[personal.Id].Name.Value);
        Assert.Equal(_pablo.Id, other.OwnerUserId.Value);
        Assert.Equal(2, _spaces.Updates);
    }

    [Fact]
    public async Task Reassigning_audits_once_with_the_list_of_Spaces_and_publishes_one_event_per_Space()
    {
        var personal = AddSpace("lucia", _lucia.Id, SpaceKind.Personal);
        var trips = AddSpace("Viajes", _lucia.Id);

        await Reassign(_root, _lucia.Id, _pablo.Id);

        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.UserSpacesReassigned);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(AuditPrincipal.User(_root.Id), record.Principal);
        Assert.Equal(_lucia.Id, record.TargetId);
        Assert.Equal(_lucia.Id.ToString(), record.Details["from"]);
        Assert.Equal(_pablo.Id.ToString(), record.Details["to"]);
        Assert.Equal("2", record.Details["count"]);
        Assert.Equal(string.Join(",", new[] { personal.Id.Value, trips.Id.Value }.Order()), record.Details["spaces"]);
        Assert.Equal("10.0.0.1", record.SourceAddress);
        var changed = _events.Published.OfType<SpaceOwnerChanged>().ToList();
        Assert.Equal(2, changed.Count);
        Assert.All(changed, e =>
        {
            Assert.Equal(_lucia.Id, e.OldOwnerUserId);
            Assert.Equal(_pablo.Id, e.NewOwnerUserId);
        });
    }

    // Escenario: la autoría se conserva (los contadores de usuario no se tocan)
    [Fact]
    public async Task Reassigning_touches_no_usage_counter_and_no_user_quota()
    {
        var trips = AddSpace("Viajes", _lucia.Id);
        _usage.Used[UsageScope.ForSpace(trips.Id)] = 500;
        _usage.Used[UsageScope.ForUser(new UserId(_lucia.Id))] = 500;
        _usage.Used[UsageScope.ForUser(new UserId(_pablo.Id))] = 70;
        _quotas.Quotas[new UserId(_pablo.Id)] = new UserQuota(new UserId(_pablo.Id), 1000);

        await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Empty(_usage.Log);
        Assert.Equal(500, _usage.Used[UsageScope.ForSpace(trips.Id)]);
        Assert.Equal(500, _usage.Used[UsageScope.ForUser(new UserId(_lucia.Id))]);
        Assert.Equal(70, _usage.Used[UsageScope.ForUser(new UserId(_pablo.Id))]);
        Assert.Equal(1000, _quotas.Quotas[new UserId(_pablo.Id)].QuotaBytes);
    }

    [Fact]
    public async Task A_Space_being_deleted_stays_and_is_listed_as_skipped_and_nothing_to_move_is_still_audited_with_count_zero()
    {
        var deleting = AddSpace("Borrando", _lucia.Id, state: SpaceState.Deleting);

        var ids = await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Empty(ids);
        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_events.Published);
        Assert.Equal(_lucia.Id, deleting.OwnerUserId.Value);
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.UserSpacesReassigned);
        Assert.Equal("0", record.Details["count"]);
        Assert.Equal("", record.Details["spaces"]);
        Assert.Equal(deleting.Id.Value.ToString(), record.Details["skipped"]);
    }

    [Fact]
    public async Task A_user_without_any_Space_is_audited_with_count_zero()
    {
        var ids = await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Empty(ids);
        var record = Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.UserSpacesReassigned);
        Assert.Equal("0", record.Details["count"]);
        Assert.Equal("", record.Details["skipped"]);
    }

    [Fact]
    public async Task The_Spaces_are_locked_in_the_order_of_their_Id_and_the_answer_stays_in_the_order_of_their_names()
    {
        var late = AddSpaceWithId(new Guid("ffffffff-0000-0000-0000-000000000001"), "Alfa", _lucia.Id);
        var early = AddSpaceWithId(new Guid("00000000-0000-0000-0000-000000000001"), "Zeta", _lucia.Id);
        var locked = new List<Guid>();
        _spaces.OnGet = id => locked.Add(id.Value);

        var ids = await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Equal([early.Id.Value, late.Id.Value], locked);
        Assert.Equal([late.Id.Value, early.Id.Value], ids); // "Alfa" before "Zeta"
    }

    private Space AddSpaceWithId(Guid id, string name, Guid owner)
    {
        var (space, root) = Space.Create(new SpaceId(id), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new UserId(owner), null, null, 30, Now);
        space.MarkOwnerInactive(Now);
        _spaces.Spaces[space.Id] = space;
        _spaces.Roots[space.Id] = root;
        return space;
    }

    // E2 fija que el admin puede ser destino de sí mismo; E3 (0081) lo sustituye por 403 cannot_take_ownership.
    [Fact]
    public async Task An_admin_cannot_take_the_ownership_of_the_Spaces_of_an_assigned_user()
    {
        var ana = _identity.Add("ana", GlobalRole.Admin);
        var space = AddSpace("Viajes", _lucia.Id);
        Scope.Restrict(_lucia.Id);

        // E3 (issue 0081): replaces the E2 expectation that the admin could be the destination of the reassignment.
        Assert.Equal("cannot_take_ownership", (await Fails(() => Reassign(ana, _lucia.Id, ana.Id))).Code);

        Assert.Equal(_lucia.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);
    }

    // TOCTOU: el origen se reactiva entre la comprobación de estado y la transacción
    [Fact]
    public async Task An_origin_reactivated_before_the_writes_is_refused_inside_the_transaction_and_nothing_moves()
    {
        var personal = AddSpace("lucia", _lucia.Id, SpaceKind.Personal);
        var trips = AddSpace("Viajes", _lucia.Id);
        var reads = 0;
        _identity.OnGetUser = id =>
        {
            if (id == _lucia.Id && ++reads == 2) // the second reading is the one inside the unit of work
                _identity.SetStatus(_lucia.Id, IdentityUserStatus.Active);
        };

        Assert.Equal("user_not_deactivated", (await Fails(() => Reassign(_root, _lucia.Id, _pablo.Id))).Code);

        AssertNothingChanged(personal, trips);
        Assert.Equal(2, reads);
    }

    // Escenario: usuario no desactivado
    [Fact]
    public async Task An_active_origin_is_refused_with_user_not_deactivated_and_nothing_changes()
    {
        var space = AddSpace("Viajes", _lucia.Id, inactive: false);
        _identity.SetStatus(_lucia.Id, IdentityUserStatus.Active);

        Assert.Equal("user_not_deactivated", (await Fails(() => Reassign(_root, _lucia.Id, _pablo.Id))).Code);

        AssertNothingChanged(space);
    }

    // Escenario: destino no activo o igual al origen
    [Fact]
    public async Task A_target_that_is_not_Active_or_is_the_origin_is_refused()
    {
        var space = AddSpace("Viajes", _lucia.Id);
        var other = _identity.Add("otra", status: IdentityUserStatus.Deactivated);
        var pending = _identity.Add("nuevo", status: IdentityUserStatus.PendingActivation);

        Assert.Equal("target_not_active", (await Fails(() => Reassign(_root, _lucia.Id, other.Id))).Code);
        Assert.Equal("target_not_active", (await Fails(() => Reassign(_root, _lucia.Id, pending.Id))).Code);
        Assert.Equal("same_user", (await Fails(() => Reassign(_root, _lucia.Id, _lucia.Id))).Code);

        AssertNothingChanged(space);
    }

    [Fact]
    public async Task An_unknown_origin_or_target_is_user_not_found()
    {
        AddSpace("Viajes", _lucia.Id);

        Assert.Equal("user_not_found", (await Fails(() => Reassign(_root, Guid.NewGuid(), _pablo.Id))).Code);
        Assert.Equal("user_not_found", (await Fails(() => Reassign(_root, _lucia.Id, Guid.NewGuid()))).Code);
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task An_admin_cannot_reassign_the_Spaces_of_an_admin_and_the_denial_is_audited()
    {
        var ana = _identity.Add("ana", GlobalRole.Admin);
        var otto = _identity.Add("otto", GlobalRole.Admin, IdentityUserStatus.Deactivated);
        var space = AddSpace("Otros", otto.Id);
        Scope.Restrict();

        var e = await Fails(() => Reassign(ana, otto.Id, _pablo.Id));

        Assert.Equal("user_not_manageable", e.Code);
        var denied = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, denied.Action);
        Assert.Equal(AuditOutcome.Denied, denied.Outcome);
        Assert.Equal(otto.Id, denied.TargetId);
        Assert.Equal("reassign", denied.Details["operation"]);
        Assert.Equal(otto.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);
        Assert.Equal(0, _spaces.Updates);
    }

    [Fact]
    public async Task An_admin_cannot_hand_the_Spaces_to_an_unassigned_user_nor_to_an_assigned_one()
    {
        var ana = _identity.Add("ana", GlobalRole.Admin);
        var otto = _identity.Add("otto", GlobalRole.Admin);
        var space = AddSpace("Viajes", _lucia.Id);
        Scope.Restrict(_lucia.Id, _pablo.Id);

        Assert.Equal("user_not_manageable", (await Fails(() => Reassign(ana, _lucia.Id, otto.Id))).Code);
        Assert.Contains(_audit.Records, r => r.Action == StorageAuditActions.AccessDenied && r.TargetId == otto.Id);
        Assert.Equal(_lucia.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);

        // E3 (issue 0081, Q52): changing the owner is a superadmin decision even towards an assigned user.
        Assert.Equal("owner_change_requires_superadmin", (await Fails(() => Reassign(ana, _lucia.Id, _pablo.Id))).Code);
        Assert.Equal(_lucia.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);
        Assert.Equal(0, _spaces.Updates);

        await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Equal(_pablo.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);
    }

    [Fact]
    public async Task A_plain_user_or_a_non_interactive_session_learns_nothing_about_the_users()
    {
        var space = AddSpace("Viajes", _lucia.Id);

        Assert.Equal("user_not_manageable", (await Fails(() => Reassign(_pablo, _lucia.Id, _pablo.Id))).Code);
        Assert.Equal("user_not_manageable", (await Fails(() => Reassign(_pablo, Guid.NewGuid(), _pablo.Id))).Code);
        Assert.Equal("interactive_session_required", (await Fails(() => Reassign(_root, _lucia.Id, _pablo.Id, SessionKind.OAuthClient))).Code);
        Assert.Equal("interactive_session_required", (await Fails(() => Reassign(_root, Guid.NewGuid(), _pablo.Id, SessionKind.Device))).Code);

        Assert.Equal(_lucia.Id, _spaces.Spaces[space.Id].OwnerUserId.Value);
        Assert.Equal(0, _spaces.Updates);
    }

    // Escenario: la reconciliación no deshace la reasignación
    [Fact]
    public async Task The_reconciliation_does_not_give_the_deactivated_user_a_new_Space()
    {
        AddSpace("lucia", _lucia.Id, SpaceKind.Personal);
        AddSpace("Viajes", _lucia.Id);
        await Reassign(_root, _lucia.Id, _pablo.Id);

        var created = await _personal.ReconcileAsync(default);
        var marks = await new OwnerInactivity(_spaces, new FakeUnitOfWork(), _identity, _personal, _audit, _time).ReconcileAsync(default);

        Assert.Equal(0, marks);
        Assert.Equal(2, created); // "root" and "pablo" have no personal Space yet; "lucia" does not get one
        Assert.DoesNotContain(_spaces.Spaces.Values, s => s.OwnerUserId.Value == _lucia.Id);
    }

    // Concurrencia con la reactivación (0067)
    [Fact]
    public async Task A_user_reactivated_during_the_reassignment_gets_a_new_personal_Space()
    {
        AddSpace("lucia", _lucia.Id, SpaceKind.Personal);
        AddSpace("Viajes", _lucia.Id);
        var done = false;
        _identity.OnGetUser = id =>
        {
            if (id == _lucia.Id && _spaces.Updates == 2 && !done) // after the writes: the reactivation lands before the check
            {
                done = true;
                _identity.SetStatus(_lucia.Id, IdentityUserStatus.Active);
            }
        };

        await Reassign(_root, _lucia.Id, _pablo.Id);

        var personal = await _spaces.FindPersonalAsync(new UserId(_lucia.Id), default);
        Assert.NotNull(personal);
        Assert.Equal("lucia-personal", personal.Name.Value); // "lucia" is taken by the Space that is now shared
    }

    [Fact]
    public async Task A_Space_that_changed_owner_meanwhile_is_left_alone()
    {
        var trips = AddSpace("Viajes", _lucia.Id);
        var other = AddSpace("Otro", _lucia.Id);
        var taken = _identity.Add("marta");
        _spaces.OnGet = id =>
        {
            if (id == trips.Id)
                _spaces.Spaces[id] = Space.Rehydrate(id, trips.Name, SpaceKind.Shared, new UserId(taken.Id), null, trips.RootNodeId, null, 30, trips.Versioning, SpaceState.Active, null, Now, Now);
        };

        var ids = await Reassign(_root, _lucia.Id, _pablo.Id);

        Assert.Equal([other.Id.Value], ids);
        Assert.Equal(taken.Id, _spaces.Spaces[trips.Id].OwnerUserId.Value);
        Assert.Equal("1", Assert.Single(_audit.Records, r => r.Action == StorageAuditActions.UserSpacesReassigned).Details["count"]);
    }
}
