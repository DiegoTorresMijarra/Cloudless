using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Use case of issue 0085 (cut and restore the inheritance of a folder, with limited share on restore, Q63) over in-memory ports.</summary>
public sealed class InheritanceUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Guid Id(string user) => _world.Named(user);

    private static void AssertFailed<T>(AclResult<T> result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(code, result.Error);
    }

    private bool IsCut(string path) => _world.Acls.TryGetValue(_world[path], out var acl) && acl.Cut;

    [Fact]
    public async Task The_owner_cuts_the_inheritance_which_is_audited_published_and_raises_the_version()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), fotos, false, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.Value);
        Assert.True(IsCut("Lucía/Fotos"));
        var record = Assert.Single(rig.Audit.Records, r => r.Action == "authorization.inheritance.cut");
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(fotos, record.NodeId);
        Assert.Equal(_world.Get(fotos).SpaceId.ToString(), record.Details["spaceId"]);
        Assert.Equal(new InheritanceChanged(fotos, _world.Get(fotos).SpaceId, true), Assert.Single(rig.Events.Published));
    }

    [Fact]
    public async Task Cutting_again_is_idempotent_and_leaves_no_new_audit_event_or_version()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), fotos, false, Ct);

        var again = await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), fotos, false, Ct);

        Assert.True(again.Succeeded);
        Assert.Equal(1, again.Value);
        Assert.Single(rig.Audit.Records, r => r.Action == "authorization.inheritance.cut");
        Assert.Single(rig.Events.Published);
    }

    [Fact]
    public async Task The_owner_restores_the_inheritance_which_is_audited_and_published()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), fotos, false, Ct);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), fotos, true, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Value);
        Assert.False(IsCut("Lucía/Fotos"));
        Assert.Single(rig.Audit.Records, r => r.Action == "authorization.inheritance.restored");
        Assert.Equal(new InheritanceChanged(fotos, _world.Get(fotos).SpaceId, false), rig.Events.Published.Last());
    }

    [Fact]
    public async Task Restoring_a_folder_that_is_not_cut_is_a_no_op_without_audit_or_event()
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world["Lucía/Fotos"], true, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Value);
        Assert.DoesNotContain(rig.Audit.Records, r => r.Action.StartsWith("authorization.inheritance"));
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task A_file_is_not_a_folder_and_the_root_of_a_Space_does_not_apply()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world["Lucía/Fotos/2026/a.jpg"], false, Ct), "not_a_folder");
        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world["Lucía"], false, Ct), "inheritance_not_applicable");
        Assert.Empty(_world.Acls);
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task A_DeviceRoot_can_be_cut()
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world["Lucía/Móvil"], false, Ct);

        Assert.True(result.Succeeded);
        Assert.True(IsCut("Lucía/Móvil"));
    }

    [Fact]
    public async Task A_missing_Node_is_node_not_found()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world.UnknownNode, false, Ct), "node_not_found");
    }

    [Fact]
    public async Task Without_share_the_request_is_denied_and_audited_even_in_the_trash_or_in_a_Space_being_deleted()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        var docs = _world["Lucía/Docs"];
        _world.TrashedNodes.Add(docs);

        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), fotos, false, Ct), "node_action_denied");
        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), docs, false, Ct), "node_action_denied");
        _world.DeletingSpaces.Add(_world.Get(fotos).SpaceId);
        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), fotos, false, Ct), "node_action_denied");

        Assert.False(IsCut("Lucía/Fotos"));
        var denied = rig.Audit.Records.Where(r => r.Action == "authorization.access.denied").ToList();
        Assert.Equal(3, denied.Count);
        Assert.All(denied, r =>
        {
            Assert.Equal(AuditOutcome.Denied, r.Outcome);
            Assert.Equal("node_action_denied", r.Details["reason"]);
            Assert.Equal("set_inheritance", r.Details["operation"]);
        });
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task With_share_a_Node_in_the_trash_or_in_a_Space_being_deleted_is_a_conflict()
    {
        var rig = new MemoryRig(_world);
        var docs = _world["Lucía/Docs"];
        _world.TrashedNodes.Add(docs);

        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), docs, false, Ct), "node_in_trash");
        _world.DeletingSpaces.Add(_world.Get(docs).SpaceId);
        AssertFailed(await rig.AclUseCases.SetInheritanceAsync(Pwa("lucia"), _world["Lucía/Fotos"], false, Ct), "space_deleting");
    }

    [Fact]
    public async Task Q63_restoring_cannot_expose_more_than_the_actor_has_and_the_mark_is_kept()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        _world.Grant("Lucía", AcePrincipal.Group(familia), NodeActions.Write);
        _world.Cut("Lucía/Fotos");
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), _world["Lucía/Fotos"], true, Ct);

        AssertFailed(result, "share_exceeds_own_permissions");
        Assert.Contains("write", result.ExcessActions!);
        Assert.True(IsCut("Lucía/Fotos"));
        var denied = Assert.Single(rig.Audit.Records, r => r.Action == "authorization.access.denied");
        Assert.Equal("share_exceeds_own_permissions", denied.Details["reason"]);
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task Q63_the_deny_of_an_ancestor_counts_too_and_only_up_to_the_next_cut()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        _world.Grant("Lucía", AcePrincipal.Group(familia), NodeActions.Delete);
        _world.Cut("Lucía/Fotos");
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("admin2")), NodeActions.Read, NodeActions.Write);
        _world.Cut("Lucía/Fotos/2026");
        _world.Grant("Lucía/Fotos/2026", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        // Above 2026 the next cut is Fotos: the ACE of Lucía (delete) is not in the union, the deny of Fotos (write) is.
        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), _world["Lucía/Fotos/2026"], true, Ct);

        AssertFailed(result, "share_exceeds_own_permissions");
        Assert.Contains("write", result.ExcessActions!);
        Assert.DoesNotContain("delete", result.ExcessActions!);
    }

    [Fact]
    public async Task Q63_restoring_within_the_actor_permissions_succeeds()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        _world.Grant("Lucía", AcePrincipal.Group(familia), NodeActions.Read);
        _world.Cut("Lucía/Fotos");
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), _world["Lucía/Fotos"], true, Ct);

        Assert.True(result.Succeeded);
        Assert.False(IsCut("Lucía/Fotos"));
    }

    [Fact]
    public async Task Cutting_has_no_limited_share_restriction()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        _world.Grant("Lucía", AcePrincipal.Group(familia), NodeActions.Write);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.SetInheritanceAsync(Pwa("pablo"), _world["Lucía/Fotos"], false, Ct);

        Assert.True(result.Succeeded);
        Assert.True(IsCut("Lucía/Fotos"));
    }

    [Fact]
    public async Task The_superadmin_in_a_foreign_Space_leaves_a_superadmin_access_entry_and_the_admin_an_admin_access_one()
    {
        var rig = new MemoryRig(_world);

        Assert.True((await rig.AclUseCases.SetInheritanceAsync(Pwa("root"), _world["Lucía/Fotos"], false, Ct)).Succeeded);
        Assert.True((await rig.AclUseCases.SetInheritanceAsync(Pwa("admin"), _world["Lucía/Docs"], false, Ct)).Succeeded);

        var superadmin = Assert.Single(rig.Audit.Records, r => r.Action == "authorization.superadmin.access");
        Assert.Equal("set_inheritance", superadmin.Details["operation"]);
        Assert.Single(rig.Audit.Records, r => r.Action == "authorization.admin.access");
    }
}
