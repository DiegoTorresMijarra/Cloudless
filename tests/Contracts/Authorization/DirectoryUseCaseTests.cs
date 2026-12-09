using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;
using DeviceCloud.Authorization.Application.Directory;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Use cases of issue 0087: directory of principals and «shared with me» over in-memory ports.</summary>
public sealed class DirectoryUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Guid Id(string user) => _world.Named(user);

    private async Task<SharedPage> Shared(string user, string? cursor = null, int? limit = null)
    {
        var result = await new MemoryRig(_world).Directory.ListSharedWithMeAsync(Pwa(user), cursor, limit, Ct);
        Assert.True(result.Succeeded, result.Error);
        return result.Value!;
    }

    [Fact]
    public async Task A_Node_shared_with_the_user_appears_with_the_individual_via_and_the_effective_actions()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.History);

        var item = Assert.Single((await Shared("pablo")).Items);

        Assert.Equal(_world["Lucía/Fotos"], item.NodeId);
        Assert.Equal(_world.Get(item.NodeId).SpaceId, item.SpaceId);
        Assert.Equal("Fotos", item.Name);
        Assert.Equal("folder", item.Kind);
        Assert.Equal(new SharedVia("user", Id("pablo"), "pablo"), item.Via);
        Assert.Equal(["history", "read"], item.Actions.Order());
    }

    [Fact]
    public async Task A_Node_shared_with_a_group_of_the_user_shows_the_group_as_via()
    {
        var group = _world.Group("pablo");
        _world.GroupNames[group] = "Familia";
        _world.Grant("Lucía/Docs", AcePrincipal.Group(group), NodeActions.Read);

        var item = Assert.Single((await Shared("pablo")).Items);

        Assert.Equal(new SharedVia("group", group, "Familia"), item.Via);
        Assert.Equal(["read"], item.Actions);
    }

    [Fact]
    public async Task An_individual_deny_of_read_hides_a_Node_shared_through_a_group()
    {
        var group = _world.Group("pablo");
        _world.Grant("Lucía/Docs", AcePrincipal.Group(group), NodeActions.Read);
        _world.Grant("Lucía/Docs", AcePrincipal.User(Id("pablo")), NodeActions.None, NodeActions.Read);

        Assert.Empty((await Shared("pablo")).Items);
    }

    [Fact]
    public async Task A_Node_in_the_trash_and_the_own_Spaces_are_not_listed()
    {
        _world.Grant("Lucía/Docs", AcePrincipal.User(Id("pablo")), NodeActions.Read);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);
        _world.TrashedNodes.Add(_world["Lucía/Docs"]);
        _world.Grant("Pablo/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        var items = (await Shared("pablo")).Items;

        Assert.Equal([_world["Lucía/Fotos"]], items.Select(i => i.NodeId));
    }

    [Fact]
    public async Task The_limit_pages_the_list_by_cursor_and_the_last_page_has_no_cursor()
    {
        foreach (var path in new[] { "Lucía/Fotos", "Lucía/Docs", "Lucía/Fotos/2026" })
            _world.Grant(path, AcePrincipal.User(Id("pablo")), NodeActions.Read);

        var first = await Shared("pablo", limit: 2);
        var second = await Shared("pablo", first.NextCursor, 2);

        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.Equal(3, first.Items.Concat(second.Items).Select(i => i.NodeId).Distinct().Count());
    }

    [Fact]
    public async Task An_invalid_cursor_is_rejected_with_invalid_cursor()
    {
        var result = await new MemoryRig(_world).Directory.ListSharedWithMeAsync(Pwa("pablo"), "not-a-guid", null, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("invalid_cursor", result.Error);
    }

    [Fact]
    public async Task The_directory_lists_only_active_users_and_matches_by_name()
    {
        _world.InactiveUsers.Add(Id("pablo"));
        var rig = new MemoryRig(_world);

        var all = (await rig.Directory.SearchPrincipalsAsync(Pwa("lucia"), null, "user", Ct)).Value!;
        var some = (await rig.Directory.SearchPrincipalsAsync(Pwa("lucia"), "ADM", "user", Ct)).Value!;

        Assert.DoesNotContain(all, h => h.Id == Id("pablo"));
        Assert.Equal(["admin", "admin2"], some.Select(h => h.Name));
        Assert.All(some, h => Assert.Equal("user", h.Type));
        Assert.StartsWith("User ", some[0].DisplayName);
    }

    [Fact]
    public async Task The_directory_finds_groups_and_filters_by_type()
    {
        var group = _world.Group("pablo");
        _world.GroupNames[group] = "Familia";
        var rig = new MemoryRig(_world);

        var groups = (await rig.Directory.SearchPrincipalsAsync(Pwa("lucia"), "fam", "group", Ct)).Value!;
        var both = (await rig.Directory.SearchPrincipalsAsync(Pwa("lucia"), "fam", null, Ct)).Value!;

        Assert.Equal(new PrincipalHit("group", group, "Familia", null), Assert.Single(groups));
        Assert.Equal(groups, both);
    }

    [Fact]
    public async Task An_unknown_type_is_rejected_with_invalid_principal_type()
    {
        var result = await new MemoryRig(_world).Directory.SearchPrincipalsAsync(Pwa("lucia"), null, "device", Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("invalid_principal_type", result.Error);
    }
}
