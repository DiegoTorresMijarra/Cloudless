using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Use cases of issue 0084 (read and change the ACL of a Node with limited share) over in-memory ports.</summary>
public sealed class AclUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Guid Id(string user) => _world.Named(user);

    private static IReadOnlyList<string> A(params string[] actions) => actions;

    private static void AssertFailed<T>(AclResult<T> result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(code, result.Error);
    }

    private static AuditRecord Single(MemoryRig rig, string action) => Assert.Single(rig.Audit.Records, r => r.Action == action);

    [Fact]
    public async Task The_owner_shares_a_Node_with_a_user_and_it_is_audited_and_published()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var result = await rig.AclUseCases.SetAceAsync(Pwa("lucia"), fotos, "user", Id("pablo"), A("read", "history"), A(), Ct);

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.Created);
        Assert.Equal(1, result.Value.Version);
        var ace = Assert.Single(_world.Acls[fotos].Aces);
        Assert.Equal(NodeActions.Read | NodeActions.History, ace.Allow);
        var record = Single(rig, "authorization.ace.set");
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(fotos, record.NodeId);
        Assert.Equal("", record.Details["allowBefore"]);
        Assert.Equal("read,history", record.Details["allowAfter"]);
        Assert.Equal(new AceChanged(fotos, _world.Get(fotos).SpaceId, "user", Id("pablo"), false), Assert.Single(rig.Events.Published));
    }

    [Fact]
    public async Task Updating_an_ACE_is_not_a_creation_and_the_audit_keeps_before_and_after()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        await rig.AclUseCases.SetAceAsync(Pwa("lucia"), fotos, "user", Id("pablo"), A("read"), A(), Ct);

        var result = await rig.AclUseCases.SetAceAsync(Pwa("lucia"), fotos, "user", Id("pablo"), A("read", "write"), A("delete"), Ct);

        Assert.True(result.Succeeded);
        Assert.False(result.Value!.Created);
        Assert.Equal(2, result.Value.Version);
        var record = rig.Audit.Records.Last(r => r.Action == "authorization.ace.set");
        Assert.Equal("read", record.Details["allowBefore"]);
        Assert.Equal("read,write", record.Details["allowAfter"]);
        Assert.Equal("", record.Details["denyBefore"]);
        Assert.Equal("delete", record.Details["denyAfter"]);
    }

    [Fact]
    public async Task Q60_the_owner_may_share_with_a_group_they_belong_to_in_their_own_Space()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("lucia", "pablo");

        var result = await rig.AclUseCases.SetAceAsync(Pwa("lucia"), _world["Lucía/Fotos"], "group", familia, A("read"), A(), Ct);

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.Created);
    }

    [Fact]
    public async Task The_owner_may_remove_an_ACE_of_a_group_they_belong_to()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("lucia", "pablo");
        var fotos = _world["Lucía/Fotos"];
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(familia), NodeActions.Read);

        var result = await rig.AclUseCases.RemoveAceAsync(Pwa("lucia"), fotos, "group", familia, Ct);

        Assert.True(result.Succeeded);
        Assert.False(_world.Acls.ContainsKey(fotos));
    }

    [Fact]
    public async Task Q60_covers_the_own_Space_only_the_superadmin_in_another_Space_is_affected_by_their_groups()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo", "root");

        var own = await rig.AclUseCases.SetAceAsync(Pwa("root"), _world["Root/Carpeta"], "group", familia, A("read"), A(), Ct);
        Assert.True(own.Succeeded);

        var other = await rig.AclUseCases.SetAceAsync(Pwa("root"), _world["Lucía/Fotos"], "group", familia, A("read"), A(), Ct);
        AssertFailed(other, "ace_affects_self");
    }

    [Fact]
    public async Task Without_share_the_request_is_denied_audited_and_the_ACL_is_unchanged()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var result = await rig.AclUseCases.SetAceAsync(Pwa("pablo"), fotos, "user", Id("lucia"), A("read"), A(), Ct);

        AssertFailed(result, "node_action_denied");
        Assert.False(_world.Acls.ContainsKey(fotos));
        var record = Single(rig, "authorization.access.denied");
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal("node_action_denied", record.Details["reason"]);
        Assert.Equal("set_ace", record.Details["operation"]);
        Assert.Empty(rig.Events.Published);
    }

    [Fact]
    public async Task The_permission_is_checked_before_the_Node_is_in_the_trash()
    {
        var rig = new MemoryRig(_world);
        var docs = _world["Lucía/Docs"];
        _world.TrashedNodes.Add(docs);

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("pablo"), docs, "user", Id("lucia"), A("read"), A(), Ct), "node_action_denied");
        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("lucia"), docs, "user", Id("pablo"), A("read"), A(), Ct), "node_in_trash");
        AssertFailed(await rig.AclUseCases.RemoveAceAsync(Pwa("lucia"), docs, "user", Id("pablo"), Ct), "node_in_trash");
    }

    [Fact]
    public async Task The_permission_is_checked_before_the_Space_is_deleting()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        _world.DeletingSpaces.Add(_world.Get(fotos).SpaceId);

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("pablo"), fotos, "user", Id("lucia"), A("read"), A(), Ct), "node_action_denied");
        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("lucia"), fotos, "user", Id("pablo"), A("read"), A(), Ct), "space_deleting");
    }

    [Fact]
    public async Task Limited_share_pablo_with_read_and_share_cannot_grant_write()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        var ana = _world.User("ana", GlobalRole.User);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.SetAceAsync(Pwa("pablo"), fotos, "user", ana, A("read", "write"), A(), Ct);

        AssertFailed(result, "share_exceeds_own_permissions");
        Assert.Equal(["write"], result.ExcessActions);
        Assert.Single(_world.Acls[fotos].Aces);
        Assert.Equal("share_exceeds_own_permissions", Single(rig, "authorization.access.denied").Details["reason"]);
    }

    [Theory]
    [InlineData("read", "", true)]
    [InlineData("read,history", "", true)]
    [InlineData("", "read", true)]
    [InlineData("read", "write", false)]
    [InlineData("admin", "", false)]
    [InlineData("share", "", true)]
    public async Task Limited_share_Allow_and_Deny_of_the_new_ACE_must_be_within_the_actor_permissions(string allow, string deny, bool accepted)
    {
        var rig = new MemoryRig(_world);
        var ana = _world.User("ana", GlobalRole.User);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.History | NodeActions.Share);

        var result = await rig.AclUseCases.SetAceAsync(Pwa("pablo"), _world["Lucía/Fotos"], "user", ana,
            allow.Length == 0 ? A() : allow.Split(','), deny.Length == 0 ? A() : deny.Split(','), Ct);

        Assert.Equal(accepted, result.Succeeded);
        if (!accepted) Assert.Equal("share_exceeds_own_permissions", result.Error);
    }

    [Fact]
    public async Task Limited_share_the_ACE_that_is_replaced_or_removed_must_also_be_within_the_actor_permissions()
    {
        var rig = new MemoryRig(_world);
        var ana = _world.User("ana", GlobalRole.User);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(ana), NodeActions.Read | NodeActions.Write);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);
        var fotos = _world["Lucía/Fotos"];

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("pablo"), fotos, "user", ana, A("read"), A(), Ct), "share_exceeds_own_permissions");
        AssertFailed(await rig.AclUseCases.RemoveAceAsync(Pwa("pablo"), fotos, "user", ana, Ct), "share_exceeds_own_permissions");
    }

    [Fact]
    public async Task The_superadmin_grants_everything_in_a_foreign_Space_and_the_access_is_audited()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var result = await rig.AclUseCases.SetAceAsync(Pwa("root"), fotos, "user", Id("pablo"), A("read", "admin"), A("token.issue"), Ct);

        Assert.True(result.Succeeded);
        var record = Single(rig, "authorization.superadmin.access");
        Assert.Equal("set_ace", record.Details["operation"]);
        Assert.Equal(fotos, record.NodeId);
    }

    [Fact]
    public async Task An_admin_assigned_over_the_owner_is_audited_via_the_owner_on_get_set_and_remove()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        Assert.True((await rig.AclUseCases.GetNodeAclAsync(Pwa("admin"), fotos, Ct)).Succeeded);
        Assert.True((await rig.AclUseCases.SetAceAsync(Pwa("admin"), fotos, "user", Id("pablo"), A("read"), A(), Ct)).Succeeded);
        Assert.True((await rig.AclUseCases.RemoveAceAsync(Pwa("admin"), fotos, "user", Id("pablo"), Ct)).Succeeded);

        var records = rig.Audit.Records.Where(r => r.Action == AuthorizationAuditActions.AdminAccess).ToArray();
        Assert.Equal(3, records.Length);
        Assert.All(records, record =>
        {
            Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
            Assert.Equal(fotos, record.NodeId);
            Assert.Equal(AuditPrincipal.User(Id("admin")), record.Principal);
            Assert.Equal(_world.Get(fotos).SpaceId.ToString(), record.Details["spaceId"]);
            Assert.Equal("owner", record.Details["via"]);
            Assert.Equal(Id("lucia").ToString(), record.Details["viaUserId"]);
        });
        Assert.All(records, record => Assert.Equal("share", record.Details["action"]));
    }

    [Fact]
    public async Task An_admin_assigned_over_the_Space_is_audited_via_the_space()
    {
        var fotos = _world["Pablo/Fotos"];
        _world.Assignments.Add((Id("admin"), AdminTargetType.Space, _world.Get(fotos).SpaceId));
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.SetAceAsync(Pwa("admin"), fotos, "user", Id("lucia"), A("read"), A(), Ct);

        Assert.True(result.Succeeded);
        var record = Single(rig, AuthorizationAuditActions.AdminAccess);
        Assert.Equal("space", record.Details["via"]);
        Assert.False(record.Details.ContainsKey("viaUserId"));
        Assert.Equal("share", record.Details["action"]);
    }

    [Fact]
    public async Task The_owner_and_a_non_admin_leave_no_admin_access_entry()
    {
        var rig = new MemoryRig(_world);

        await rig.AclUseCases.GetNodeAclAsync(Pwa("lucia"), _world["Lucía/Fotos"], Ct);
        await rig.AclUseCases.SetAceAsync(Pwa("lucia"), _world["Lucía/Fotos"], "user", Id("pablo"), A("read"), A(), Ct);

        Assert.DoesNotContain(rig.Audit.Records, r => r.Action == AuthorizationAuditActions.AdminAccess);
    }

    [Fact]
    public async Task The_superadmin_in_their_own_Space_leaves_no_superadmin_entry()
    {
        var rig = new MemoryRig(_world);

        await rig.AclUseCases.SetAceAsync(Pwa("root"), _world["Root/Carpeta"], "user", Id("pablo"), A("read"), A(), Ct);

        Assert.DoesNotContain(rig.Audit.Records, r => r.Action == "authorization.superadmin.access");
    }

    [Theory]
    [InlineData("lucia", "Lucía/Fotos")]
    [InlineData("admin", "Lucía/Fotos")]
    [InlineData("root", "Lucía/Fotos")]
    public async Task ace_affects_self_applies_to_every_actor_type_for_their_own_user(string actor, string node)
    {
        var rig = new MemoryRig(_world);
        var id = _world[node];

        var result = await rig.AclUseCases.SetAceAsync(Pwa(actor), id, "user", Id(actor), A("read"), A(), Ct);

        AssertFailed(result, "ace_affects_self");
        Assert.False(_world.Acls.ContainsKey(id));
        Assert.Equal("ace_affects_self", Single(rig, "authorization.access.denied").Details["reason"]);
    }

    [Fact]
    public async Task ace_affects_self_applies_to_a_group_the_actor_belongs_to_when_they_are_not_the_owner()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        var fotos = _world["Lucía/Fotos"];
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(familia), NodeActions.Read);

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("pablo"), fotos, "group", familia, A("read"), A(), Ct), "ace_affects_self");
        AssertFailed(await rig.AclUseCases.RemoveAceAsync(Pwa("pablo"), fotos, "group", familia, Ct), "ace_affects_self");
    }

    [Fact]
    public async Task Q60_does_not_exempt_an_assigned_admin_from_a_group_they_belong_to()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("admin");

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("admin"), _world["Lucía/Fotos"], "group", familia, A("read"), A(), Ct), "ace_affects_self");
    }

    [Fact]
    public async Task Request_validations_give_their_exact_codes()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        var lucia = Pwa("lucia");

        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "user", Id("pablo"), A("fly"), A(), Ct), "invalid_action");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "robot", Id("pablo"), A("read"), A(), Ct), "invalid_principal_type");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "user", Id("pablo"), A(), A(), Ct), "empty_ace");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "user", Id("pablo"), A("read"), A("read"), Ct), "conflicting_flags");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, _world.UnknownNode, "user", Id("pablo"), A("read"), A(), Ct), "node_not_found");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "user", Guid.NewGuid(), A("read"), A(), Ct), "principal_not_found");
        AssertFailed(await rig.AclUseCases.SetAceAsync(lucia, fotos, "group", Guid.NewGuid(), A("read"), A(), Ct), "principal_not_found");
        Assert.False(_world.Acls.ContainsKey(fotos));
    }

    [Fact]
    public async Task A_deactivated_user_cannot_receive_an_ACE()
    {
        var rig = new MemoryRig(_world);
        _world.InactiveUsers.Add(Id("pablo"));

        AssertFailed(await rig.AclUseCases.SetAceAsync(Pwa("lucia"), _world["Lucía/Fotos"], "user", Id("pablo"), A("read"), A(), Ct), "principal_not_active");
    }

    [Fact]
    public async Task Removing_an_ACE_that_does_not_exist_gives_ace_not_found()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AclUseCases.RemoveAceAsync(Pwa("lucia"), _world["Lucía/Fotos"], "user", Id("pablo"), Ct), "ace_not_found");
    }

    [Fact]
    public async Task Removing_an_ACE_is_audited_with_before_and_after_and_published()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read, NodeActions.Write);

        var result = await rig.AclUseCases.RemoveAceAsync(Pwa("lucia"), fotos, "user", Id("pablo"), Ct);

        Assert.True(result.Succeeded);
        Assert.False(_world.Acls.ContainsKey(fotos));
        var record = Single(rig, "authorization.ace.removed");
        Assert.Equal("read", record.Details["allowBefore"]);
        Assert.Equal("write", record.Details["denyBefore"]);
        Assert.Equal(new AceChanged(fotos, _world.Get(fotos).SpaceId, "user", Id("pablo"), true), Assert.Single(rig.Events.Published));
    }

    [Fact]
    public async Task The_request_cache_is_cleared_after_a_change()
    {
        var rig = new MemoryRig(_world);
        var runs = 0;
        await rig.Cache.GetOrAddAsync("probe", "k", () => Task.FromResult(++runs));

        await rig.AclUseCases.SetAceAsync(Pwa("lucia"), _world["Lucía/Fotos"], "user", Id("pablo"), A("read"), A(), Ct);
        await rig.Cache.GetOrAddAsync("probe", "k", () => Task.FromResult(++runs));

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Reading_the_ACL_needs_share_or_admin()
    {
        var rig = new MemoryRig(_world);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.Read);

        AssertFailed(await rig.AclUseCases.GetNodeAclAsync(Pwa("pablo"), _world["Lucía/Fotos"], Ct), "node_action_denied");
        AssertFailed(await rig.AclUseCases.GetNodeAclAsync(Pwa("lucia"), _world.UnknownNode, Ct), "node_not_found");
        Assert.Contains(rig.Audit.Records, r => r.Action == "authorization.access.denied" && r.Details["operation"] == "get_acl");
    }

    [Fact]
    public async Task Reading_the_ACL_lists_entries_with_names_and_the_inherited_ancestors_the_actor_can_read()
    {
        var rig = new MemoryRig(_world);
        var familia = _world.Group("pablo");
        _world.GroupNames[familia] = "Familia";
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(familia), NodeActions.Read);
        _world.Grant("Lucía/Fotos/2026", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.GetNodeAclAsync(Pwa("pablo"), _world["Lucía/Fotos/2026"], Ct);

        Assert.True(result.Succeeded);
        var view = result.Value!;
        Assert.Equal("pablo", Assert.Single(view.Entries).PrincipalName);
        var inherited = Assert.Single(view.Inherited);
        Assert.Equal(_world["Lucía/Fotos"], inherited.NodeId);
        Assert.Equal("Fotos", inherited.Name);
        Assert.Equal("Familia", Assert.Single(inherited.Entries).PrincipalName);
    }

    [Fact]
    public async Task Inherited_ancestors_above_a_cut_are_not_listed()
    {
        var rig = new MemoryRig(_world);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("lucia")), NodeActions.Read);
        _world.Grant("Lucía/Fotos/2026", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);
        _world.Cut("Lucía/Fotos/2026");

        var result = await rig.AclUseCases.GetNodeAclAsync(Pwa("pablo"), _world["Lucía/Fotos/2026"], Ct);

        Assert.True(result.Succeeded);
        Assert.True(result.Value!.InheritanceCut);
        Assert.Empty(result.Value.Inherited);
    }

    [Fact]
    public async Task Inherited_ancestors_the_actor_cannot_read_hide_their_name_and_id()
    {
        var rig = new MemoryRig(_world);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("lucia")), NodeActions.Read, NodeActions.None);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), NodeActions.None, NodeActions.Read);
        _world.Grant("Lucía/Fotos/2026", AcePrincipal.User(Id("pablo")), NodeActions.Read | NodeActions.Share);

        var result = await rig.AclUseCases.GetNodeAclAsync(Pwa("pablo"), _world["Lucía/Fotos/2026"], Ct);

        Assert.True(result.Succeeded);
        var inherited = Assert.Single(result.Value!.Inherited);
        Assert.Null(inherited.NodeId);
        Assert.Null(inherited.Name);
    }

    [Fact]
    public void Templates_are_reader_editor_and_manager_with_their_actions()
    {
        var rig = new MemoryRig(_world);

        var templates = rig.AclUseCases.ListAclTemplates(Pwa("lucia"));

        Assert.Equal(["reader", "editor", "manager"], templates.Select(t => t.Name));
        Assert.Equal(["read", "history"], templates[0].Actions);
        Assert.Equal(10, templates[2].Actions.Count);
    }
}
