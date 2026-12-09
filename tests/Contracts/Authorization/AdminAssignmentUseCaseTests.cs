using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Use cases of issue 0079 (assign, unassign, list) over in-memory ports: results, audit, events and idempotency.</summary>
public sealed class AdminAssignmentUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Guid Id(string user) => _world.Named(user);

    private Guid SpaceOf(string name) => _world.SpaceInfo.First(s => s.Value.Name == name).Key;

    private static void AssertFailed<T>(AssignmentResult<T> result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(code, result.Error);
    }

    [Fact]
    public async Task The_superadmin_assigns_a_Space_to_an_admin_and_it_is_audited_and_published()
    {
        var rig = new MemoryRig(_world);
        var space = SpaceOf("Lucía");

        var result = await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin2"), AssignmentTarget.Space(space), Ct);

        Assert.True(result.Succeeded);
        Assert.True(result.Value);
        Assert.Contains((Id("admin2"), AdminTargetType.Space, space), _world.Assignments);
        var record = Assert.Single(rig.Audit.Records);
        Assert.Equal("authorization.admin_assignment.created", record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal("manual", record.Details["origin"]);
        Assert.Equal(new AdminAssignmentChanged(Id("admin2"), "space", space, true, "manual"), Assert.Single(rig.Events.Published));
    }

    [Fact]
    public async Task Assigning_twice_creates_no_second_audit_entry_nor_event()
    {
        var rig = new MemoryRig(_world);
        var target = AssignmentTarget.Space(SpaceOf("Lucía"));
        await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin2"), target, Ct);

        var again = await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin2"), target, Ct);

        Assert.True(again.Succeeded);
        Assert.False(again.Value);
        Assert.Single(rig.Audit.Records);
        Assert.Single(rig.Events.Published);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("lucia")]
    public async Task Anyone_but_the_superadmin_is_denied_and_the_denial_is_audited(string actor)
    {
        var rig = new MemoryRig(_world);
        var space = SpaceOf("Lucía");

        var result = await rig.AssignmentUseCases.AssignToAdminAsync(Pwa(actor), Id("admin"), AssignmentTarget.Space(space), Ct);

        AssertFailed(result, "superadmin_required");
        Assert.DoesNotContain((Id("admin"), AdminTargetType.Space, space), _world.Assignments);
        var record = Assert.Single(rig.Audit.Records);
        Assert.Equal("authorization.access.denied", record.Action);
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task Assigning_a_user_as_admin_is_not_an_admin_and_assigning_an_admin_as_a_managed_user_is_not_assignable()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("pablo"), AssignmentTarget.Space(SpaceOf("Lucía")), Ct), "not_an_admin");
        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.User(Id("admin2")), Ct), "target_not_assignable");
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task Unknown_user_or_Space_is_not_found_and_a_Space_being_deleted_is_a_conflict()
    {
        var rig = new MemoryRig(_world);
        var deleting = SpaceOf("Pablo");
        _world.DeletingSpaces.Add(deleting);

        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Guid.NewGuid(), AssignmentTarget.Space(SpaceOf("Lucía")), Ct), "user_not_found");
        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.User(Guid.NewGuid()), Ct), "user_not_found");
        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.Space(Guid.NewGuid()), Ct), "space_not_found");
        AssertFailed(await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.Space(deleting), Ct), "space_deleting");
    }

    [Fact]
    public async Task Unassigning_an_explicit_Space_assignment_removes_it_and_audits_the_removal()
    {
        var rig = new MemoryRig(_world);
        var target = AssignmentTarget.Space(SpaceOf("Lucía"));
        _world.Assignments.Add((Id("admin2"), AdminTargetType.Space, target.Id));

        var result = await rig.AssignmentUseCases.UnassignFromAdminAsync(Pwa("root"), Id("admin2"), target, Ct);

        Assert.True(result.Succeeded);
        Assert.DoesNotContain((Id("admin2"), AdminTargetType.Space, target.Id), _world.Assignments);
        var record = Assert.Single(rig.Audit.Records);
        Assert.Equal("authorization.admin_assignment.removed", record.Action);
        Assert.Equal("manual", record.Details["origin"]);
        Assert.Equal(new AdminAssignmentChanged(Id("admin2"), "space", target.Id, false, "manual"), Assert.Single(rig.Events.Published));
    }

    [Fact]
    public async Task Unassigning_something_that_does_not_exist_is_assignment_not_found()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AssignmentUseCases.UnassignFromAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.User(Id("pablo")), Ct), "assignment_not_found");
        Assert.Empty(rig.Audit.Records);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Space_reachable_through_its_owner_cannot_be_unassigned_with_or_without_an_explicit_row(bool explicitRow)
    {
        var viajes = _world.Space("Viajes", Id("pablo"));
        _world.Assignments.Add((Id("admin"), AdminTargetType.User, Id("pablo")));
        if (explicitRow) _world.Assignments.Add((Id("admin"), AdminTargetType.Space, viajes));
        var rig = new MemoryRig(_world);

        var result = await rig.AssignmentUseCases.UnassignFromAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.Space(viajes), Ct);

        AssertFailed(result, "space_reachable_via_user");
        Assert.Equal(Id("pablo"), result.ViaUserId);
        Assert.Equal(explicitRow, _world.Assignments.Contains((Id("admin"), AdminTargetType.Space, viajes)));
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task An_explicit_Space_assignment_is_removed_when_the_owner_is_not_assigned_to_the_admin()
    {
        var rig = new MemoryRig(_world);
        var lucia = SpaceOf("Lucía");
        _world.Assignments.Remove((Id("admin"), AdminTargetType.User, Id("lucia")));
        _world.Assignments.Add((Id("admin"), AdminTargetType.Space, lucia));

        var result = await rig.AssignmentUseCases.UnassignFromAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.Space(lucia), Ct);

        Assert.True(result.Succeeded);
        Assert.Equal("authorization.admin_assignment.removed", Assert.Single(rig.Audit.Records).Action);
    }

    [Fact]
    public async Task The_listing_of_an_admin_shows_stored_assignments_with_origin_and_the_dynamic_Spaces_of_assigned_users()
    {
        var viajes = _world.Space("Viajes", Id("pablo"));
        var lucia = SpaceOf("Lucía");
        _world.Assignments.Add((Id("admin"), AdminTargetType.User, Id("pablo")));
        _world.Assignments.Add((Id("admin"), AdminTargetType.Space, SpaceOf("Admin2")));
        var rig = new MemoryRig(_world);

        var view = (await rig.AssignmentUseCases.ListAdminAssignmentsAsync(Pwa("root"), Id("admin"), Ct)).Value!;

        Assert.Equal(["lucia", "pablo"], view.Users.Select(u => u.UserName).Order());
        Assert.All(view.Users, u => Assert.Equal("manual", u.Origin));
        var explicitSpace = Assert.Single(view.Spaces, s => s.Origin == "manual");
        Assert.Equal("Admin2", explicitSpace.Name);
        Assert.NotNull(explicitSpace.AssignedAt);
        var viaPablo = view.Spaces.Where(s => s.Origin == "owner_assigned" && s.ViaUserId == Id("pablo")).Select(s => s.Name).Order().ToList();
        Assert.Equal(["Pablo", "Viajes"], viaPablo);
        Assert.All(view.Spaces.Where(s => s.Origin == "owner_assigned"), s => Assert.Null(s.AssignedAt));
        Assert.Contains(view.Spaces, s => s.SpaceId == lucia && s.ViaUserId == Id("lucia"));
        Assert.Contains(view.Spaces, s => s.SpaceId == viajes);
    }

    [Fact]
    public async Task The_listing_of_an_unknown_or_non_admin_user_fails_and_a_removed_user_assignment_removes_the_dynamic_Spaces()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AssignmentUseCases.ListAdminAssignmentsAsync(Pwa("root"), Guid.NewGuid(), Ct), "user_not_found");
        AssertFailed(await rig.AssignmentUseCases.ListAdminAssignmentsAsync(Pwa("root"), Id("pablo"), Ct), "not_an_admin");

        await rig.AssignmentUseCases.UnassignFromAdminAsync(Pwa("root"), Id("admin"), AssignmentTarget.User(Id("lucia")), Ct);
        var view = (await rig.AssignmentUseCases.ListAdminAssignmentsAsync(Pwa("root"), Id("admin"), Ct)).Value!;
        Assert.Empty(view.Spaces);
        Assert.Empty(view.Users);
    }

    [Theory]
    [InlineData("lucia")]
    [InlineData("root")]
    public async Task My_assignments_are_only_for_admins(string caller)
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AssignmentUseCases.ListMyAssignmentsAsync(Pwa(caller), Ct);

        AssertFailed(result, "insufficient_role");
        Assert.Equal("authorization.access.denied", Assert.Single(rig.Audit.Records).Action);
    }

    [Fact]
    public async Task My_assignments_list_the_scope_of_the_calling_admin()
    {
        var rig = new MemoryRig(_world);

        var view = (await rig.AssignmentUseCases.ListMyAssignmentsAsync(Pwa("admin"), Ct)).Value!;

        Assert.Equal("lucia", Assert.Single(view.Users).UserName);
        Assert.Equal("Lucía", Assert.Single(view.Spaces).Name);
    }

    [Fact]
    public async Task The_admins_of_a_target_come_with_name_and_origin_and_only_the_superadmin_asks()
    {
        var rig = new MemoryRig(_world);

        var admins = (await rig.AssignmentUseCases.ListAdminsOfAsync(Pwa("root"), AssignmentTarget.User(Id("lucia")), Ct)).Value!;
        var denied = await rig.AssignmentUseCases.ListAdminsOfAsync(Pwa("admin"), AssignmentTarget.User(Id("lucia")), Ct);

        Assert.Equal(new AdminOfView(Id("admin"), "admin", "manual"), Assert.Single(admins));
        AssertFailed(denied, "superadmin_required");
    }

    [Fact]
    public async Task A_mutation_clears_the_request_cache_so_the_same_request_sees_it()
    {
        var rig = new MemoryRig(_world);
        var space = SpaceOf("Lucía");
        var admin = Pwa("admin2");
        Assert.False(await rig.Scope.CanAdministerSpaceAsync(admin, space, Ct));

        await rig.AssignmentUseCases.AssignToAdminAsync(Pwa("root"), Id("admin2"), AssignmentTarget.Space(space), Ct);

        Assert.True(await rig.Scope.CanAdministerSpaceAsync(admin, space, Ct));
    }
}
