using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Acl;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using DomainActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Use cases of issue 0086 (explain the effective permissions and «my permissions») over in-memory ports.</summary>
public sealed class ExplainPermissionsUseCaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Guid Id(string user) => _world.Named(user);

    private static string[] AllActions => [.. DeviceCloud.Authorization.Contracts.NodeActions.All];

    private static void AssertFailed<T>(AclResult<T> result, string code)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(code, result.Error);
    }

    private static ExplainedActionView Action(PermissionExplanationView view, string action) => Assert.Single(view.Actions, a => a.Action == action);

    private static void AssertAll(PermissionExplanationView view, bool allowed, string reason)
    {
        Assert.Equal(AllActions.Order(), view.Actions.Select(a => a.Action).Order());
        Assert.All(view.Actions, a =>
        {
            Assert.Equal(allowed, a.Allowed);
            Assert.Equal(reason, a.Reason);
        });
    }

    [Fact]
    public async Task A_group_member_is_explained_with_the_deciding_Node_the_group_and_its_entries()
    {
        var group = _world.Group("pablo");
        _world.GroupNames[group] = "Familia";
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(group), DomainActions.Read | DomainActions.History);
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos/2026"], "user", Id("pablo"), Ct);

        Assert.True(result.Succeeded);
        var view = result.Value!;
        Assert.Equal(_world["Lucía/Fotos/2026"], view.NodeId);
        Assert.Equal(new ExplainedPrincipalView("user", Id("pablo"), "pablo"), view.Principal);
        Assert.Equal("acl", view.Basis);
        Assert.Equal(_world["Lucía/Fotos"], view.DecidingNodeId);
        Assert.Equal("groups", view.DecidedBy);
        Assert.False(view.InheritanceCut);
        Assert.Null(view.InheritanceCutAt);
        var entry = Assert.Single(view.DecidingEntries);
        Assert.Equal(("group", group, "Familia"), (entry.PrincipalType, entry.PrincipalId, entry.PrincipalName));
        Assert.Equal(["read", "history"], entry.Allow);
        Assert.Empty(entry.Deny);
        Assert.Equal(new ExplainedActionView("read", true, "allowed_by_ace"), Action(view, "read"));
        Assert.Equal(new ExplainedActionView("history", true, "allowed_by_ace"), Action(view, "history"));
        Assert.Equal(new ExplainedActionView("write", false, "not_granted_by_ace"), Action(view, "write"));
    }

    [Fact]
    public async Task An_inheritance_cut_is_reported_and_every_action_is_no_ace()
    {
        _world.Folder("Lucía/Privado");
        _world.File("Lucía/Privado/notas.txt");
        _world.Grant("Lucía", AcePrincipal.User(Id("pablo")), DomainActions.Read);
        _world.Cut("Lucía/Privado");
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Privado/notas.txt"], "user", Id("pablo"), Ct);

        Assert.True(result.Succeeded);
        var view = result.Value!;
        Assert.Equal("none", view.Basis);
        Assert.True(view.InheritanceCut);
        Assert.Equal(_world["Lucía/Privado"], view.InheritanceCutAt);
        Assert.Null(view.DecidingNodeId);
        Assert.Null(view.DecidedBy);
        Assert.Empty(view.DecidingEntries);
        AssertAll(view, false, "no_ace");
    }

    [Fact]
    public async Task Without_parameters_the_owner_explains_themself_and_a_deny_does_not_touch_the_owner()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("lucia")), DomainActions.None, DomainActions.Read);
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], null, null, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal("owner", result.Value!.Basis);
        Assert.Equal(new ExplainedPrincipalView("user", Id("lucia"), "lucia"), result.Value.Principal);
        AssertAll(result.Value, true, "owner");
    }

    [Fact]
    public async Task The_owner_sees_the_admin_assignment_and_the_superadmin_as_they_are()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var admin = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), fotos, "user", Id("admin"), Ct);
        var root = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), fotos, "user", Id("root"), Ct);

        Assert.Equal("admin_assignment", admin.Value!.Basis);
        AssertAll(admin.Value, true, "admin_assignment");
        Assert.Equal("superadmin", root.Value!.Basis);
        AssertAll(root.Value, true, "superadmin");
    }

    [Fact]
    public async Task An_actor_with_an_ACL_basis_does_not_tell_an_assigned_admin_from_a_superadmin()
    {
        var marta = _world.User("marta", GlobalRole.Admin);
        _world.Assignments.Add((marta, AdminTargetType.Space, _world.Get(_world["Lucía"]).SpaceId));
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), DomainActions.Share);
        var rig = new MemoryRig(_world);

        var assigned = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("pablo"), _world["Lucía/Fotos"], "user", marta, Ct);
        var superadmin = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("pablo"), _world["Lucía/Fotos"], "user", Id("root"), Ct);

        Assert.Equal("privileged", assigned.Value!.Basis);
        AssertAll(assigned.Value, true, "privileged");
        Assert.Equal("privileged", superadmin.Value!.Basis);
        AssertAll(superadmin.Value, true, "privileged");
    }

    [Fact]
    public async Task An_actor_without_read_on_the_deciding_and_cut_Nodes_gets_them_as_null_but_the_cut_is_still_flagged()
    {
        _world.Folder("Lucía/Privado");
        _world.File("Lucía/Privado/notas.txt");
        _world.Grant("Lucía/Privado", AcePrincipal.User(Id("pablo")), DomainActions.Share);
        _world.Cut("Lucía/Privado");
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("pablo"), _world["Lucía/Privado/notas.txt"], null, null, Ct);

        Assert.True(result.Succeeded);
        var view = result.Value!;
        Assert.Equal("acl", view.Basis);
        Assert.True(view.InheritanceCut);
        Assert.Null(view.InheritanceCutAt);
        Assert.Null(view.DecidingNodeId);
        Assert.Equal("individual", view.DecidedBy);
        Assert.Equal(["share"], Assert.Single(view.DecidingEntries).Allow);
    }

    [Fact]
    public async Task An_actor_that_can_read_the_deciding_Node_sees_its_id()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), DomainActions.Share | DomainActions.Read);
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("pablo"), _world["Lucía/Fotos/2026"], null, null, Ct);

        Assert.Equal(_world["Lucía/Fotos"], result.Value!.DecidingNodeId);
    }

    [Fact]
    public async Task Without_share_or_admin_it_is_denied_and_audited()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), DomainActions.Read);
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("pablo"), fotos, null, null, Ct);

        AssertFailed(result, "node_action_denied");
        var record = Assert.Single(rig.Audit.Records, r => r.Action == "authorization.access.denied");
        Assert.Equal(AuditOutcome.Denied, record.Outcome);
        Assert.Equal(fotos, record.NodeId);
        Assert.Equal("explain_permissions", record.Details["operation"]);
        Assert.Equal("node_action_denied", record.Details["reason"]);
    }

    [Theory]
    [InlineData("token")]
    [InlineData("device")]
    [InlineData("nonsense")]
    public async Task A_principal_type_that_is_not_user_or_group_is_rejected(string type)
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], type, Guid.NewGuid(), Ct);

        AssertFailed(result, "invalid_principal_type");
        Assert.DoesNotContain(rig.Audit.Records, r => r.Action == "authorization.access.denied");
    }

    [Fact]
    public async Task Only_one_of_the_two_parameters_is_an_invalid_principal_type()
    {
        var rig = new MemoryRig(_world);

        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], "user", null, Ct), "invalid_principal_type");
        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], null, Id("pablo"), Ct), "invalid_principal_type");
    }

    [Fact]
    public async Task A_user_or_group_that_does_not_exist_is_not_found_and_so_is_the_Node()
    {
        var rig = new MemoryRig(_world);
        var fotos = _world["Lucía/Fotos"];

        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), fotos, "user", Guid.NewGuid(), Ct), "principal_not_found");
        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), fotos, "group", Guid.NewGuid(), Ct), "principal_not_found");
        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world.UnknownNode, null, null, Ct), "node_not_found");
    }

    [Fact]
    public async Task A_Token_cannot_explain_because_it_never_holds_share()
    {
        var rig = new MemoryRig(_world);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), Id("lucia"), GlobalRole.User,
            new TokenScope([_world["Lucía/Fotos"]], ["read"]), null, null);

        AssertFailed(await rig.AclUseCases.ExplainPermissionsAsync(token, _world["Lucía/Fotos"], null, null, Ct), "node_action_denied");
    }

    [Fact]
    public async Task The_superadmin_explaining_in_a_foreign_Space_is_audited_and_in_their_own_it_is_not()
    {
        var rig = new MemoryRig(_world);

        var foreign = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("root"), _world["Lucía/Fotos"], "user", Id("pablo"), Ct);
        Assert.True(foreign.Succeeded);
        var record = Assert.Single(rig.Audit.Records, r => r.Action == "authorization.superadmin.access");
        Assert.Equal("explain_permissions", record.Details["operation"]);
        Assert.Equal(_world["Lucía/Fotos"], record.NodeId);

        var own = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("root"), _world["Root/Carpeta"], "user", Id("pablo"), Ct);
        Assert.True(own.Succeeded);
        Assert.Single(rig.Audit.Records, r => r.Action == "authorization.superadmin.access");
    }

    [Fact]
    public async Task An_assigned_admin_explaining_leaves_the_admin_access_audit()
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("admin"), _world["Lucía/Fotos"], "user", Id("pablo"), Ct);

        Assert.True(result.Succeeded);
        Assert.Single(rig.Audit.Records, r => r.Action == "authorization.admin.access");
    }

    [Fact]
    public async Task A_group_is_explained_as_a_user_with_no_individual_ACE_and_no_other_group()
    {
        var group = _world.Group("pablo");
        var other = _world.Group("pablo");
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(group), DomainActions.Read);
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(other), DomainActions.Write);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), DomainActions.Delete);
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.ExplainPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], "group", group, Ct);

        Assert.True(result.Succeeded);
        var view = result.Value!;
        Assert.Equal("group", view.Principal.Type);
        Assert.Equal(group, view.Principal.Id);
        Assert.Equal("groups", view.DecidedBy);
        Assert.Equal(group, Assert.Single(view.DecidingEntries).PrincipalId);
        Assert.True(Action(view, "read").Allowed);
        Assert.False(Action(view, "write").Allowed);
        Assert.False(Action(view, "delete").Allowed);
    }

    // ---- GetMyPermissions ----

    [Fact]
    public async Task My_permissions_of_a_Token_follow_its_scope_and_are_empty_outside_it()
    {
        var rig = new MemoryRig(_world);
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), Id("lucia"), GlobalRole.User,
            new TokenScope([_world["Lucía/Fotos"]], ["read"]), null, null);

        var inScope = await rig.AclUseCases.GetMyPermissionsAsync(token, _world["Lucía/Fotos/2026"], Ct);
        var outside = await rig.AclUseCases.GetMyPermissionsAsync(token, _world["Lucía/Docs"], Ct);

        Assert.Equal(["read"], inScope.Value);
        Assert.True(outside.Succeeded);
        Assert.Empty(outside.Value!);
    }

    [Fact]
    public async Task My_permissions_of_the_owner_are_the_whole_catalogue_in_catalogue_order()
    {
        var rig = new MemoryRig(_world);

        var result = await rig.AclUseCases.GetMyPermissionsAsync(Pwa("lucia"), _world["Lucía/Fotos"], Ct);

        Assert.Equal(AllActions, result.Value);
    }

    [Fact]
    public async Task My_permissions_without_any_access_is_empty_and_an_unknown_Node_is_not_found()
    {
        var rig = new MemoryRig(_world);

        var none = await rig.AclUseCases.GetMyPermissionsAsync(Pwa("pablo"), _world["Lucía/Fotos"], Ct);
        var unknown = await rig.AclUseCases.GetMyPermissionsAsync(Pwa("pablo"), _world.UnknownNode, Ct);

        Assert.True(none.Succeeded);
        Assert.Empty(none.Value!);
        AssertFailed(unknown, "node_not_found");
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task The_effective_actions_of_a_Device_are_limited_to_its_reach_without_sensitive_actions()
    {
        var rig = new MemoryRig(_world);
        var device = new CurrentPrincipal(PrincipalType.Device, AuthorizationWorld.LuciaDevice, Id("lucia"), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);

        var inReach = await rig.Service.GetEffectiveActionsAsync(device, _world["Lucía/Móvil/DCIM"], Ct);
        var outside = await rig.Service.GetEffectiveActionsAsync(device, _world["Lucía/Docs"], Ct);
        // Issue 0217: the REST use case refuses a Device; the reach is still what the port other modules use reports.
        AssertFailed(await rig.AclUseCases.GetMyPermissionsAsync(device, _world["Lucía/Móvil/DCIM"], Ct), "session_kind_not_allowed");

        Assert.Contains("read", inReach);
        Assert.DoesNotContain("share", inReach);
        Assert.DoesNotContain("admin", inReach);
        Assert.DoesNotContain("token.issue", inReach);
        Assert.Empty(outside);
    }

    [Fact]
    public async Task The_effective_actions_of_the_queries_port_are_the_same_set()
    {
        var rig = new MemoryRig(_world);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(Id("pablo")), DomainActions.Read | DomainActions.History);

        var set = await rig.Service.GetEffectiveActionsAsync(Pwa("pablo"), _world["Lucía/Fotos"], Ct);

        Assert.Equal(["history", "read"], set.Order());
        Assert.Empty(await rig.Service.GetEffectiveActionsAsync(Pwa("pablo"), _world.UnknownNode, Ct));
    }

    // ---- property: the explanation is AuthorizeAsync, action by action ----

    [Fact]
    public async Task The_explanation_matches_AuthorizeAsync_action_by_action_over_random_installations()
    {
        var random = new Random(86);
        for (var round = 0; round < 60; round++)
        {
            var world = AuthorizationWorld.Standard();
            var marta = world.User("marta", GlobalRole.Admin);
            world.Assignments.Add((marta, AdminTargetType.Space, world.Get(world["Lucía"]).SpaceId));
            var groups = new[] { world.Group("pablo"), world.Group("pablo", "admin2") };

            // One extra user per group: only member of it, with no individual ACE, to compare with the explanation of the group.
            var onlyIn = new Dictionary<Guid, Guid>();
            foreach (var g in groups)
            {
                var member = world.User("only-" + g.ToString("N"), GlobalRole.User);
                world.Groups[g].Add(member);
                onlyIn[g] = member;
            }

            var paths = new[] { "Lucía", "Lucía/Fotos", "Lucía/Fotos/2026", "Lucía/Fotos/2026/a.jpg", "Lucía/Docs", "Lucía/Móvil/DCIM" };
            foreach (var path in paths)
            {
                if (random.Next(3) == 0)
                    world.Cut(path);
                var principals = new[] { AcePrincipal.User(world.Named("pablo")), AcePrincipal.User(world.Named("admin2")), AcePrincipal.Group(groups[0]), AcePrincipal.Group(groups[1]) };
                foreach (var principal in principals.Where(_ => random.Next(3) == 0))
                {
                    var allow = RandomMask(random);
                    var deny = RandomMask(random) & ~allow;
                    world.Grant(path, principal, allow, deny);
                }
            }

            var rig = new MemoryRig(world);
            var owner = new CurrentPrincipal(PrincipalType.User, world.Named("lucia"), world.Named("lucia"), GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

            foreach (var path in paths)
            {
                var node = world[path];
                var users = new[] { "lucia", "pablo", "admin", "admin2", "root", "marta" };
                foreach (var name in users)
                {
                    var id = world.Named(name);
                    var principal = new CurrentPrincipal(PrincipalType.User, id, id, world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
                    await AssertSameAsync(rig, owner, principal, "user", id, node, path);
                }

                foreach (var g in groups)
                {
                    var member = onlyIn[g];
                    var principal = new CurrentPrincipal(PrincipalType.User, member, member, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
                    await AssertSameAsync(rig, owner, principal, "group", g, node, path);
                }
            }
        }
    }

    private static DomainActions RandomMask(Random random) =>
        NodeActionCatalog.Singles.Where(_ => random.Next(3) == 0).Aggregate(DomainActions.None, (m, a) => m | a);

    private static async Task AssertSameAsync(MemoryRig rig, CurrentPrincipal actor, CurrentPrincipal compareWith, string type, Guid id, Guid node, string path)
    {
        var explained = await rig.AclUseCases.ExplainPermissionsAsync(actor, node, type, id, Ct);
        Assert.True(explained.Succeeded, $"{type} {id} on {path}: {explained.Error}");
        Assert.Equal(AllActions.Order(), explained.Value!.Actions.Select(a => a.Action).Order());
        foreach (var action in explained.Value.Actions)
        {
            var decision = await rig.Service.AuthorizeAsync(compareWith, action.Action, node, Ct);
            Assert.Equal(decision is AuthorizationDecision.Allowed, action.Allowed);
            var expectedReason = decision switch
            {
                AuthorizationDecision.Allowed { Basis: DecisionBasis.Owner } => "owner",
                AuthorizationDecision.Allowed { Basis: DecisionBasis.Superadmin } => "superadmin",
                AuthorizationDecision.Allowed { Basis: DecisionBasis.AdminAssignment } => "admin_assignment",
                AuthorizationDecision.Allowed => "allowed_by_ace",
                AuthorizationDecision.Denied { Reason: DenialReason.NoAce } => "no_ace",
                AuthorizationDecision.Denied { Reason: DenialReason.DeniedByAce } => "denied_by_ace",
                AuthorizationDecision.Denied { Reason: DenialReason.NotGrantedByAce } => "not_granted_by_ace",
                _ => throw new InvalidOperationException("unexpected decision " + decision),
            };
            Assert.True(expectedReason == action.Reason, $"{type} {id} on {path}, {action.Action}: expected {expectedReason} but got {action.Reason}");
        }
    }
}
