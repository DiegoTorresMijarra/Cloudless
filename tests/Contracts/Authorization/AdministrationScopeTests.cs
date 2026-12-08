using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// Truth table of <c>IAdministrationScope</c> (issue 0079): actor role x session type x explicit Space assignment or assignment of the owner x
/// current role of the owner. In-memory ports.
/// </summary>
public sealed class AdministrationScopeTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal As(string user, PrincipalType type = PrincipalType.User, SessionKind? session = SessionKind.Pwa)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(type, id, id, _world.Roles[id], null, Guid.NewGuid(), type == PrincipalType.Token ? null : session);
    }

    private Guid Space(string name) => _world.SpaceInfo.First(s => s.Value.Name == name).Key;

    public static TheoryData<string, string, bool> SpaceRows => new()
    {
        // actor, Space, expected (Standard: admin has the user lucia assigned; nothing else)
        { "root", "Pablo", true },
        { "admin", "Lucía", true },          // dynamic, via the owner (Q53)
        { "admin", "Pablo", false },         // owner not assigned
        { "admin2", "Lucía", false },        // another admin
        { "lucia", "Lucía", false },         // a user is not an administrator even of their own Space
    };

    [Theory]
    [MemberData(nameof(SpaceRows))]
    public async Task CanAdministerSpace_follows_the_role_and_the_assignments(string actor, string space, bool expected)
    {
        var rig = new MemoryRig(_world);

        Assert.Equal(expected, await rig.Scope.CanAdministerSpaceAsync(As(actor), Space(space), Ct));
    }

    [Theory]
    [InlineData(PrincipalType.Token, SessionKind.Pwa)]
    [InlineData(PrincipalType.User, SessionKind.OAuthClient)]
    [InlineData(PrincipalType.User, SessionKind.Device)]
    [InlineData(PrincipalType.Device, SessionKind.Device)]
    public async Task Only_an_interactive_session_administers_even_the_superadmin_and_an_assigned_admin(PrincipalType type, SessionKind session)
    {
        var rig = new MemoryRig(_world);

        Assert.False(await rig.Scope.CanAdministerSpaceAsync(As("root", type, session), Space("Lucía"), Ct));
        Assert.False(await rig.Scope.CanAdministerSpaceAsync(As("admin", type, session), Space("Lucía"), Ct));
        Assert.False(await rig.Scope.CanManageUserAsync(As("admin", type, session), _world.Named("lucia"), Ct));
    }

    [Fact]
    public async Task An_explicit_Space_assignment_administers_the_Space_even_if_the_owner_is_not_assigned()
    {
        _world.Assignments.Add((_world.Named("admin2"), AdminTargetType.Space, Space("Pablo")));
        var rig = new MemoryRig(_world);

        Assert.True(await rig.Scope.CanAdministerSpaceAsync(As("admin2"), Space("Pablo"), Ct));
        Assert.False(await rig.Scope.CanAdministerSpaceAsync(As("admin2"), Space("Lucía"), Ct));
    }

    [Theory]
    [InlineData(GlobalRole.Admin)]
    [InlineData(GlobalRole.Superadmin)]
    public async Task The_assignment_of_a_user_is_inert_once_the_user_stops_having_role_user(GlobalRole newRole)
    {
        var rig = new MemoryRig(_world);
        _world.SetRole(_world.Named("lucia"), newRole);

        Assert.False(await rig.Scope.CanAdministerSpaceAsync(As("admin"), Space("Lucía"), Ct));
        Assert.False(await rig.Scope.CanManageUserAsync(As("admin"), _world.Named("lucia"), Ct));
        Assert.Empty((await rig.Scope.GetScopeAsync(_world.Named("admin"), Ct)).SpaceIds);
    }

    [Fact]
    public async Task The_dynamic_scope_follows_a_transfer_of_the_Space_to_another_owner()
    {
        var rig = new MemoryRig(_world);
        _world.Transfer(Space("Lucía"), _world.Named("pablo"));

        Assert.False(await rig.Scope.CanAdministerSpaceAsync(As("admin"), Space("Lucía"), Ct));
    }

    public static TheoryData<string, string, bool> UserRows => new()
    {
        { "root", "pablo", true },
        { "admin", "lucia", true },
        { "admin", "pablo", false },
        { "admin2", "lucia", false },
        { "lucia", "lucia", false },
    };

    [Theory]
    [MemberData(nameof(UserRows))]
    public async Task CanManageUser_follows_the_role_and_the_assignments(string actor, string user, bool expected)
    {
        var rig = new MemoryRig(_world);

        Assert.Equal(expected, await rig.Scope.CanManageUserAsync(As(actor), _world.Named(user), Ct));
    }

    [Fact]
    public async Task GetScope_returns_the_users_and_all_their_active_Spaces_plus_the_explicit_ones()
    {
        var viajes = _world.Space("Viajes", _world.Named("lucia"));
        _world.Assignments.Add((_world.Named("admin"), AdminTargetType.Space, Space("Pablo")));
        _world.Assignments.Add((_world.Named("admin"), AdminTargetType.Space, Space("Root")));
        _world.DeletingSpaces.Add(Space("Root"));
        var rig = new MemoryRig(_world);

        var scope = await rig.Scope.GetScopeAsync(_world.Named("admin"), Ct);

        Assert.Equal([_world.Named("lucia")], scope.UserIds);
        Assert.Equal(new[] { Space("Lucía"), viajes, Space("Pablo") }.Order(), scope.SpaceIds);
    }

    [Fact]
    public async Task GetScope_of_a_non_admin_is_empty()
    {
        var rig = new MemoryRig(_world);

        Assert.Empty((await rig.Scope.GetScopeAsync(_world.Named("lucia"), Ct)).SpaceIds);
        Assert.Empty((await rig.Scope.GetScopeAsync(Guid.NewGuid(), Ct)).UserIds);
    }

    [Fact]
    public async Task A_Space_being_deleted_is_not_in_the_scope_of_the_owner_assignment()
    {
        _world.DeletingSpaces.Add(Space("Lucía"));
        var rig = new MemoryRig(_world);

        Assert.DoesNotContain(Space("Lucía"), (await rig.Scope.GetScopeAsync(_world.Named("admin"), Ct)).SpaceIds);
    }
}
