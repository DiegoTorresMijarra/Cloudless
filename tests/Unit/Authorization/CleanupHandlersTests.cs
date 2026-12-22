using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Identity;
using Xunit;

namespace DeviceCloud.Unit.Tests.Authorization;

/// <summary>Issue 0091: cleanup handlers of <c>NodePurged</c>, <c>SpaceDeleted</c> and <c>UserRoleChanged</c> (authorization.md 7.9). Application layer, with fakes.</summary>
public class CleanupHandlersTests
{
    private readonly CleanupAcls _acls = new();
    private readonly CleanupAssignments _assignments = new();
    private readonly CleanupCache _cache = new();
    private readonly CleanupAudit _audit = new();
    private readonly CleanupEvents _events = new();
    private readonly CleanupStorage _storage = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
    private readonly Guid _space = Guid.NewGuid();
    private readonly Guid _marta = Guid.NewGuid();

    private NodePurgedHandler NodePurged() => new(_acls, new CleanupUnitOfWork(), _cache);
    private SpaceDeletedHandler SpaceDeleted() => new(_acls, _assignments, new CleanupUnitOfWork(), _cache, _audit, _events, _time, _storage);
    private UserRoleChangedHandler RoleChanged() => new(_assignments, new CleanupUnitOfWork(), _cache, _audit, _events, _time);

    private static IReadOnlyDictionary<string, string> Details(AuditRecord record) => record.Details!;

    // Escenario: purgar un Nodo (papelera vaciada) borra su ACL y la de sus descendientes
    [Fact]
    public async Task Purging_Nodes_deletes_their_ACL_and_leaves_the_others()
    {
        var purged = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var kept = Guid.NewGuid();
        foreach (var id in purged.Append(kept)) _acls.Rows[id] = _space;

        await NodePurged().HandleAsync(new NodePurged(_space, purged), CancellationToken.None);

        Assert.Equal([kept], _acls.Rows.Keys);
        Assert.Equal(1, _cache.Clears);
    }

    // Escenario: un NodePurged repetido no falla ni cambia nada
    [Fact]
    public async Task A_repeated_NodePurged_neither_fails_nor_changes_anything()
    {
        var purged = Guid.NewGuid();
        var kept = Guid.NewGuid();
        _acls.Rows[purged] = _space;
        _acls.Rows[kept] = _space;
        var @event = new NodePurged(_space, [purged]);

        await NodePurged().HandleAsync(@event, CancellationToken.None);
        await NodePurged().HandleAsync(@event, CancellationToken.None);

        Assert.Equal([kept], _acls.Rows.Keys);
        Assert.Empty(_audit.Records);
    }

    // Escenario: borrar un Espacio borra sus ACE y su asignación a marta
    [Fact]
    public async Task Deleting_a_Space_removes_its_ACLs_and_assignments_audited_with_origin_space_deleted()
    {
        var node = Guid.NewGuid();
        var otherNode = Guid.NewGuid();
        _acls.Rows[node] = _space;
        _acls.Rows[otherNode] = Guid.NewGuid();
        var otherSpace = Guid.NewGuid();
        _assignments.Add(_marta, AdminTargetType.Space, _space);
        _assignments.Add(_marta, AdminTargetType.Space, otherSpace);

        await SpaceDeleted().HandleAsync(new SpaceDeleted(_space), CancellationToken.None);

        Assert.Equal([otherNode], _acls.Rows.Keys);
        Assert.Equal([new AssignmentRow(_marta, AdminTargetType.Space, otherSpace)], _assignments.Rows);
        var record = Assert.Single(_audit.Records);
        Assert.Equal((AuthorizationAuditActions.AdminAssignmentRemoved, AuditPrincipalType.System, _marta), (record.Action, record.Principal.Type, record.TargetId));
        Assert.Equal(AssignmentOrigins.SpaceDeleted, Details(record)["origin"]);
        Assert.Equal("space", Details(record)["targetType"]);
        Assert.Equal(_space.ToString(), Details(record)["targetId"]);
        var published = Assert.IsType<AdminAssignmentChanged>(Assert.Single(_events.Published));
        Assert.Equal((_marta, "space", _space, false, AssignmentOrigins.SpaceDeleted), (published.AdminUserId, published.TargetType, published.TargetId, published.Assigned, published.Origin));
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task A_repeated_SpaceDeleted_audits_and_publishes_nothing_more()
    {
        _assignments.Add(_marta, AdminTargetType.Space, _space);

        await SpaceDeleted().HandleAsync(new SpaceDeleted(_space), CancellationToken.None);
        await SpaceDeleted().HandleAsync(new SpaceDeleted(_space), CancellationToken.None);

        Assert.Single(_audit.Records);
        Assert.Single(_events.Published);
        Assert.Empty(_assignments.Rows);
    }

    // Escenario: un admin degradado pierde sus asignaciones
    [Theory]
    [InlineData(GlobalRole.User)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task A_user_that_stops_being_admin_loses_all_their_assignments_audited_with_origin_role_changed(GlobalRole newRole)
    {
        var space = Guid.NewGuid();
        var managed = Guid.NewGuid();
        _assignments.Add(_marta, AdminTargetType.Space, space);
        _assignments.Add(_marta, AdminTargetType.User, managed);
        var other = Guid.NewGuid();
        _assignments.Add(other, AdminTargetType.Space, space);

        await RoleChanged().HandleAsync(new UserRoleChanged(_marta, GlobalRole.Admin, newRole, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal([new AssignmentRow(other, AdminTargetType.Space, space)], _assignments.Rows);
        Assert.Equal(2, _audit.Records.Count);
        Assert.All(_audit.Records, r =>
        {
            Assert.Equal((AuthorizationAuditActions.AdminAssignmentRemoved, AuditPrincipalType.System, _marta), (r.Action, r.Principal.Type, r.TargetId));
            Assert.Equal(AssignmentOrigins.RoleChanged, Details(r)["origin"]);
        });
        Assert.Equal(["space", "user"], _audit.Records.Select(r => Details(r)["targetType"]).Order());
        Assert.Equal(2, _events.Published.Count);
        Assert.Equal(1, _cache.Clears);
    }

    [Fact]
    public async Task A_target_user_that_stops_being_user_loses_the_assignments_that_target_them()
    {
        var other = Guid.NewGuid();
        var admins = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var admin in admins) _assignments.Add(admin, AdminTargetType.User, _marta);
        _assignments.Add(admins[0], AdminTargetType.User, other);

        await RoleChanged().HandleAsync(new UserRoleChanged(_marta, GlobalRole.User, GlobalRole.Admin, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal([new AssignmentRow(admins[0], AdminTargetType.User, other)], _assignments.Rows);
        Assert.Equal(admins.Order(), _audit.Records.Select(r => r.TargetId!.Value).Order());
        Assert.All(_audit.Records, r => Assert.Equal((AssignmentOrigins.RoleChanged, _marta.ToString()), (Details(r)["origin"], Details(r)["targetId"])));
    }

    [Fact]
    public async Task A_role_change_that_keeps_both_roles_relevant_removes_nothing_and_a_repeat_audits_nothing_more()
    {
        _assignments.Add(_marta, AdminTargetType.Space, _space);
        _assignments.Add(Guid.NewGuid(), AdminTargetType.User, _marta);

        await RoleChanged().HandleAsync(new UserRoleChanged(_marta, GlobalRole.Superadmin, GlobalRole.Superadmin, Guid.NewGuid()), CancellationToken.None);
        await RoleChanged().HandleAsync(new UserRoleChanged(_marta, GlobalRole.Admin, GlobalRole.Admin, Guid.NewGuid()), CancellationToken.None);
        Assert.Equal(2, _assignments.Rows.Count);
        Assert.Empty(_audit.Records);

        var demotion = new UserRoleChanged(_marta, GlobalRole.Admin, GlobalRole.User, Guid.NewGuid());
        await RoleChanged().HandleAsync(demotion, CancellationToken.None);
        await RoleChanged().HandleAsync(demotion, CancellationToken.None);
        Assert.Single(_audit.Records);
    }
}
