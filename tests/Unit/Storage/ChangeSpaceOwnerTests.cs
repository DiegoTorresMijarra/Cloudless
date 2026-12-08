using DeviceCloud.Audit.Contracts;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Application.Authorization;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;
using PrincipalType = DeviceCloud.Identity.Contracts.PrincipalType;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Issue 0082 (authorization.md 7.6, ADR-0023 rule 4): who may change the owner of a Space and to whom, with fakes of every port.</summary>
public class ChangeSpaceOwnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeSpaceRepository _spaces = new();
    private readonly FakeIdentityQueries _identity = new();
    private readonly FakeAuditLog _audit = new();
    private readonly CapturingStorageEvents _events = new();
    private readonly FakeAdministrationScope _scope = new();
    private readonly SpaceUseCases _sut;
    private readonly IdentityUserSummary _root;
    private readonly IdentityUserSummary _marta;
    private readonly IdentityUserSummary _pablo;
    private readonly IdentityUserSummary _ana;

    public ChangeSpaceOwnerTests()
    {
        var authorization = new FakeAuthorization(_spaces);
        var time = new FakeTimeProvider(Now);
        _sut = new SpaceUseCases(_spaces, new FakeUnitOfWork(), new FakeUsageCounters(), _identity, new StorageAdministrationGate(_scope), new FixedStorageSettings(),
            authorization, new NodeAccessGuard(authorization, _audit, time), _audit, _events, time);
        _root = _identity.Add("root", GlobalRole.Superadmin);
        _marta = _identity.Add("marta", GlobalRole.Admin);
        _pablo = _identity.Add("pablo");
        _ana = _identity.Add("ana");
    }

    private static CurrentPrincipal Principal(IdentityUserSummary user, SessionKind kind = SessionKind.Pwa) =>
        new(PrincipalType.User, user.Id, user.Id, user.Role, null, Guid.NewGuid(), kind);

    private async Task<SpaceView> ViajesOfAsync(IdentityUserSummary owner)
    {
        var view = await _sut.CreateAsync(Principal(_root), new CreateSpaceCommand("Viajes", owner.Id), null, default);
        _audit.Records.Clear();
        _events.Published.Clear();
        return view;
    }

    private static async Task<SpaceException> Fails(Func<Task> action) => await Assert.ThrowsAsync<SpaceException>(action);

    private void AssertDeniedAndUnchanged(SpaceView space, Guid originalOwner, string code)
    {
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.AccessDenied, record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(space.Id, record.TargetId);
        Assert.Equal("owner", record.Details!["operation"]);
        Assert.Equal(code, record.Details["error"]);
        Assert.Empty(_events.Published);
        Assert.Equal(originalOwner, _spaces.Spaces[new SpaceId(space.Id)].OwnerUserId.Value);
    }

    // Escenario: permiso denegado a un admin sin asignación
    [Fact]
    public async Task An_admin_without_the_Space_in_scope_gets_space_not_manageable_and_it_is_audited()
    {
        var space = await ViajesOfAsync(_pablo);
        _scope.RestrictSpaces();

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_marta), space.Id, _ana.Id, null, default));

        Assert.Equal("space_not_manageable", error.Code);
        AssertDeniedAndUnchanged(space, _pablo.Id, "space_not_manageable");
    }

    // Escenario: un admin no se nombra propietario
    [Fact]
    public async Task An_admin_cannot_name_themselves_owner()
    {
        var space = await ViajesOfAsync(_pablo);

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_marta), space.Id, _marta.Id, null, default));

        Assert.Equal("cannot_take_ownership", error.Code);
        AssertDeniedAndUnchanged(space, _pablo.Id, "cannot_take_ownership");
    }

    // Escenario: un admin no cambia el propietario a un usuario que tiene asignado (blanqueo)
    [Fact]
    public async Task An_admin_cannot_name_an_assigned_user_owner_but_the_superadmin_can()
    {
        var space = await ViajesOfAsync(_pablo);
        _scope.Restrict(_ana.Id);

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_marta), space.Id, _ana.Id, null, default));

        Assert.Equal("owner_change_requires_superadmin", error.Code);
        AssertDeniedAndUnchanged(space, _pablo.Id, "owner_change_requires_superadmin");
        _audit.Records.Clear();
        var view = await _sut.ChangeOwnerAsync(Principal(_root), space.Id, _ana.Id, null, default);
        Assert.Equal(_ana.Id, view.OwnerUserId);
    }

    // Escenario: el admin elige un propietario fuera de su alcance
    [Fact]
    public async Task An_admin_naming_an_unassigned_user_gets_user_not_manageable()
    {
        var space = await ViajesOfAsync(_pablo);
        _scope.Restrict();

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_marta), space.Id, _ana.Id, null, default));

        Assert.Equal("user_not_manageable", error.Code);
        AssertDeniedAndUnchanged(space, _pablo.Id, "user_not_manageable");
    }

    // Escenario: un admin no puede enumerar usuarios con el cambio de propietario
    [Fact]
    public async Task An_admin_cannot_enumerate_users_with_unknown_deactivated_or_empty_owners()
    {
        var space = await ViajesOfAsync(_pablo);
        var gone = _identity.Add("gone", status: IdentityUserStatus.Deactivated);
        _scope.Restrict();

        foreach (var target in new[] { Guid.NewGuid(), gone.Id, Guid.Empty })
        {
            var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_marta), space.Id, target, null, default));
            Assert.Equal("user_not_manageable", error.Code);
        }
        Assert.Equal(3, _audit.Records.Count);
        Assert.All(_audit.Records, r => Assert.Equal(StorageAuditActions.AccessDenied, r.Action));
        Assert.Equal(_pablo.Id, _spaces.Spaces[new SpaceId(space.Id)].OwnerUserId.Value);
    }

    // Escenario: el superadmin se nombra propietario
    [Fact]
    public async Task The_superadmin_can_name_themselves_owner_and_it_is_audited()
    {
        var space = await ViajesOfAsync(_pablo);

        var view = await _sut.ChangeOwnerAsync(Principal(_root), space.Id, _root.Id, null, default);

        Assert.Equal(_root.Id, view.OwnerUserId);
        var record = Assert.Single(_audit.Records);
        Assert.Equal(StorageAuditActions.SpaceOwnerChanged, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        var changed = Assert.IsType<SpaceOwnerChanged>(Assert.Single(_events.Published));
        Assert.Equal((_pablo.Id, _root.Id), (changed.OldOwnerUserId, changed.NewOwnerUserId));
    }

    // Escenario: el superadmin conserva las reglas de E2 sobre el destino
    [Fact]
    public async Task The_superadmin_still_gets_the_owner_checks_of_E2()
    {
        var space = await ViajesOfAsync(_pablo);
        var gone = _identity.Add("gone", status: IdentityUserStatus.Deactivated);

        Assert.Equal("owner_not_found", (await Fails(() => _sut.ChangeOwnerAsync(Principal(_root), space.Id, Guid.NewGuid(), null, default))).Code);
        Assert.Equal("owner_not_active", (await Fails(() => _sut.ChangeOwnerAsync(Principal(_root), space.Id, gone.Id, null, default))).Code);
        Assert.Equal("invalid_owner", (await Fails(() => _sut.ChangeOwnerAsync(Principal(_root), space.Id, Guid.Empty, null, default))).Code);
    }

    // Escenario: Token o usuario sin rol de administración
    [Fact]
    public async Task A_non_interactive_Token_and_a_plain_user_cannot_change_the_owner()
    {
        var space = await ViajesOfAsync(_pablo);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), _root.Id, _root.Role, null, null, null);

        Assert.Equal("interactive_session_required", (await Fails(() => _sut.ChangeOwnerAsync(token, space.Id, _ana.Id, null, default))).Code);
        Assert.Equal("space_not_manageable", (await Fails(() => _sut.ChangeOwnerAsync(Principal(_pablo), space.Id, _ana.Id, null, default))).Code);
        Assert.Equal(_pablo.Id, _spaces.Spaces[new SpaceId(space.Id)].OwnerUserId.Value);
    }

    // Escenario: dos cambios de propietario a la vez (escritura condicional)
    [Fact]
    public async Task A_change_whose_owner_changed_meanwhile_is_space_owner_changed_and_applies_nothing()
    {
        var space = await ViajesOfAsync(_pablo);
        var id = new SpaceId(space.Id);
        var reads = 0;
        _spaces.OnGet = _ =>
        {
            // The first reading authorizes; the second one (inside the transaction, with the lock) finds another owner.
            if (++reads != 2)
                return;
            var s = _spaces.Spaces[id];
            _spaces.Spaces[id] = Space.Rehydrate(s.Id, s.Name, s.Kind, new UserId(_ana.Id), s.CreatedByUserId, s.RootNodeId, s.QuotaBytes, s.TrashDays,
                s.Versioning, s.State, s.OwnerInactiveSince, s.CreatedAt, s.UpdatedAt);
        };

        var error = await Fails(() => _sut.ChangeOwnerAsync(Principal(_root), space.Id, _root.Id, null, default));

        Assert.Equal("space_owner_changed", error.Code);
        Assert.Equal(0, _spaces.Updates);
        Assert.Empty(_audit.Records);
        Assert.Empty(_events.Published);
        Assert.Equal(_ana.Id, _spaces.Spaces[id].OwnerUserId.Value);
    }
}
