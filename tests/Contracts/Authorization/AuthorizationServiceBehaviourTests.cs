using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Application.Settings;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;
using ServiceActions = DeviceCloud.Authorization.Contracts.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// Behaviour of the real <see cref="DeviceCloud.Authorization.Application.AuthorizationService"/> that the shared suite does not cover (issue 0077):
/// ACL resolution, consistent read of the path, per-request cache and the audit of the admin access. In-memory ports, no database.
/// </summary>
public sealed class AuthorizationServiceBehaviourTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private static async Task<AuthorizationDecision> Decide(MemoryRig rig, CurrentPrincipal principal, string action, Guid node) =>
        await rig.Service.AuthorizeAsync(principal, action, node, Ct);

    private static void AssertDenied(AuthorizationDecision decision, DenialReason reason) =>
        Assert.Equal(reason, Assert.IsType<AuthorizationDecision.Denied>(decision).Reason);

    private static AuthorizationDecision.Allowed AssertAllowed(AuthorizationDecision decision) =>
        Assert.IsType<AuthorizationDecision.Allowed>(decision);

    // ---- ACL resolution ----

    [Fact]
    public async Task A_member_of_a_group_with_an_ACE_reads_the_subtree_and_nothing_else()
    {
        var group = _world.Group("pablo");
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(group), Actions.Read);
        var rig = new MemoryRig(_world);

        var allowed = AssertAllowed(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos/2026/a.jpg"]));
        Assert.Equal(DecisionBasis.Acl, allowed.Basis);
        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Write, _world["Lucía/Fotos/2026/a.jpg"]), DenialReason.NotGrantedByAce);
        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Docs"]), DenialReason.NoAce);
    }

    [Fact]
    public async Task Without_any_ACE_a_user_who_is_not_the_owner_is_denied_with_NoAce()
    {
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.NoAce);
    }

    [Fact]
    public async Task The_owner_is_immune_to_a_deny_ACE_on_their_own_Space()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("lucia")), Actions.None, Actions.Read);
        var rig = new MemoryRig(_world);

        var allowed = AssertAllowed(await Decide(rig, Pwa("lucia"), ServiceActions.Read, _world["Lucía/Fotos/2026"]));
        Assert.Equal(DecisionBasis.Owner, allowed.Basis);
    }

    [Fact]
    public async Task An_individual_ACE_wins_over_the_ACEs_of_the_groups()
    {
        var group = _world.Group("pablo");
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(group), Actions.Read);
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), Actions.None, Actions.Read);
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.DeniedByAce);
    }

    [Fact]
    public async Task Among_groups_a_deny_wins_over_a_grant()
    {
        var allow = _world.Group("pablo");
        var deny = _world.Group("pablo");
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(allow), Actions.Read);
        _world.Grant("Lucía/Fotos", AcePrincipal.Group(deny), Actions.None, Actions.Read);
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.DeniedByAce);
    }

    [Fact]
    public async Task The_nearest_Node_with_an_ACE_decides()
    {
        var pablo = AcePrincipal.User(_world.Named("pablo"));
        _world.Grant("Lucía", pablo, Actions.Read);
        _world.Grant("Lucía/Fotos", pablo, Actions.None, Actions.Read);
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos/2026/a.jpg"]), DenialReason.DeniedByAce);
        AssertAllowed(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Docs"]));
    }

    [Fact]
    public async Task A_Node_without_inheritance_cuts_the_ACEs_of_its_ancestors()
    {
        _world.Grant("Lucía", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        _world.Cut("Lucía/Fotos");
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos/2026/a.jpg"]), DenialReason.NoAce);
        AssertAllowed(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Docs"]));
    }

    [Fact]
    public async Task Revoking_an_ACE_is_visible_to_the_next_request_because_nothing_is_cached_across_requests()
    {
        var pablo = AcePrincipal.User(_world.Named("pablo"));
        _world.Grant("Lucía/Fotos", pablo, Actions.Read);

        AssertAllowed(await Decide(new MemoryRig(_world), Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]));
        _world.Acls.Clear();
        AssertDenied(await Decide(new MemoryRig(_world), Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.NoAce);
    }

    // ---- superadmin ----

    [Fact]
    public async Task A_superadmin_in_a_Pwa_session_is_allowed_with_the_Superadmin_basis_and_no_admin_audit()
    {
        var rig = new MemoryRig(_world);

        var allowed = AssertAllowed(await Decide(rig, Pwa("root"), ServiceActions.Read, _world["Lucía/Fotos"]));

        Assert.Equal(DecisionBasis.Superadmin, allowed.Basis);
        Assert.True(allowed.AuditAsSuperadmin);
        Assert.Empty(rig.Audit.Records);
    }

    // ---- admin assignment and its audit ----

    [Fact]
    public async Task An_admin_with_an_assignment_over_the_user_is_audited_via_the_owner()
    {
        var rig = new MemoryRig(_world);
        var admin = Pwa("admin");
        var node = _world["Lucía/Fotos"];

        var allowed = AssertAllowed(await Decide(rig, admin, ServiceActions.Read, node));

        Assert.Equal(DecisionBasis.AdminAssignment, allowed.Basis);
        Assert.False(allowed.AuditAsSuperadmin);
        var record = Assert.Single(rig.Audit.Records);
        Assert.Equal(AuthorizationAuditActions.AdminAccess, record.Action);
        Assert.Equal(AuditOutcome.Succeeded, record.Outcome);
        Assert.Equal(node, record.NodeId);
        Assert.Equal(AuditPrincipal.User(admin.UserId), record.Principal);
        Assert.Equal(_world.Get(node).SpaceId.ToString(), record.Details["spaceId"]);
        Assert.Equal(ServiceActions.Read, record.Details["action"]);
        Assert.Equal("owner", record.Details["via"]);
        Assert.Equal(_world.Named("lucia").ToString(), record.Details["viaUserId"]);
    }

    [Fact]
    public async Task An_admin_with_an_assignment_over_the_Space_is_audited_via_the_space()
    {
        var space = _world.Get(_world["Pablo/Fotos"]).SpaceId;
        _world.Assignments.Add((_world.Named("admin"), AdminTargetType.Space, space));
        var rig = new MemoryRig(_world);

        AssertAllowed(await Decide(rig, Pwa("admin"), ServiceActions.Write, _world["Pablo/Fotos"]));

        var record = Assert.Single(rig.Audit.Records);
        Assert.Equal("space", record.Details["via"]);
        Assert.False(record.Details.ContainsKey("viaUserId"));
    }

    [Fact]
    public async Task An_assignment_over_a_user_does_not_cover_a_Space_whose_owner_is_now_an_admin()
    {
        // Q53: the Space of admin2 (role admin) is not covered by an assignment over the user admin2.
        _world.Assignments.Add((_world.Named("admin"), AdminTargetType.User, _world.Named("admin2")));
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("admin"), ServiceActions.Read, _world["Admin2/Carpeta"]), DenialReason.NoAce);
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task An_admin_without_assignment_is_denied_and_not_audited()
    {
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, Pwa("admin"), ServiceActions.Read, _world["Pablo/Fotos"]), DenialReason.NoAce);
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task The_owner_and_an_ACE_do_not_write_an_admin_audit()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world);

        AssertAllowed(await Decide(rig, Pwa("lucia"), ServiceActions.Read, _world["Lucía/Fotos"]));
        AssertAllowed(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]));
        AssertAllowed(await Decide(rig, Pwa("admin"), ServiceActions.Read, _world["Admin/Docs"]));

        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task An_admin_who_also_has_an_ACE_on_a_Space_of_a_user_not_assigned_uses_the_ACE_without_admin_audit()
    {
        _world.Grant("Pablo/Fotos", AcePrincipal.User(_world.Named("admin")), Actions.Read);
        var rig = new MemoryRig(_world);

        AssertAllowed(await Decide(rig, Pwa("admin"), ServiceActions.Read, _world["Pablo/Fotos"]));

        Assert.Empty(rig.Audit.Records);
    }

    // ---- consistent read of the path (5.4) ----

    [Fact]
    public async Task A_move_between_the_two_reads_of_the_path_repeats_the_read()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world);
        // The first read of the ancestors is followed by a move of Docs below Fotos: the second read differs and a new attempt decides.
        rig.Storage.AfterAncestorRead = calls =>
        {
            if (calls == 1) _world.Reparent("Lucía/Docs", "Lucía/Fotos");
        };

        AssertAllowed(await Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Docs"]));

        Assert.Equal(4, rig.Storage.AncestorCalls);
    }

    [Fact]
    public async Task A_path_that_keeps_changing_raises_AuthorizationBusyException_after_the_attempts()
    {
        var rig = new MemoryRig(_world, new AuthorizationSettingsSnapshot { AncestorRecheckAttempts = 3 });
        var flip = false;
        rig.Storage.AfterAncestorRead = _ =>
        {
            flip = !flip;
            _world.Reparent("Lucía/Docs", flip ? "Lucía/Fotos" : "Lucía");
        };

        var busy = await Assert.ThrowsAsync<AuthorizationBusyException>(() => Decide(rig, Pwa("pablo"), ServiceActions.Read, _world["Lucía/Docs"]));

        Assert.Equal("authorization_busy", AuthorizationBusyException.Code);
        Assert.True(busy.RetryAfter > TimeSpan.Zero);
        Assert.Equal(6, rig.Storage.AncestorCalls);
    }

    // ---- client grants (16.1) ----

    private CurrentPrincipal Granted(string user, string folder, Guid? sessionId = null)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], new TokenScope([_world[folder]], [ServiceActions.Read]), sessionId,
            SessionKind.OAuthClient) { GrantId = Guid.NewGuid() };
    }

    [Fact]
    public async Task Two_grants_of_the_same_user_do_not_share_cached_decisions()
    {
        var rig = new MemoryRig(_world);
        var fotos = Granted("lucia", "Lucía/Fotos");
        var docs = Granted("lucia", "Lucía/Docs");

        AssertAllowed(await Decide(rig, fotos, ServiceActions.Read, _world["Lucía/Fotos"]));
        AssertDenied(await Decide(rig, docs, ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.OutOfClientGrant);

        // The batch leaves its decisions in the same cache.
        await rig.Service.AuthorizeManyAsync(fotos, ServiceActions.Read, [_world["Lucía/Fotos/2026"]], Ct);
        AssertDenied(await Decide(rig, docs, ServiceActions.Read, _world["Lucía/Fotos/2026"]), DenialReason.OutOfClientGrant);
    }

    /// <summary>
    /// pablo reads Docs, not Fotos; the grant covers Fotos only. While the decision is being taken, <c>Fotos/2026</c> moves below Docs: the ACL is
    /// read over the new path, so the grant has to be checked over that same path.
    /// </summary>
    private MemoryRig MovedOutOfTheGrant()
    {
        _world.Grant("Lucía/Docs", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world);
        rig.Storage.AfterAncestorRead = calls =>
        {
            if (calls == 1) _world.Reparent("Lucía/Fotos/2026", "Lucía/Docs");
        };
        return rig;
    }

    [Fact]
    public async Task A_Node_moved_out_of_the_grant_during_the_decision_is_denied()
    {
        var rig = MovedOutOfTheGrant();

        AssertDenied(await Decide(rig, Granted("pablo", "Lucía/Fotos"), ServiceActions.Read, _world["Lucía/Fotos/2026"]), DenialReason.OutOfClientGrant);
    }

    [Fact]
    public async Task A_Node_moved_out_of_the_grant_during_a_batch_is_denied()
    {
        var rig = MovedOutOfTheGrant();
        var node = _world["Lucía/Fotos/2026"];

        var batch = await rig.Service.AuthorizeManyAsync(Granted("pablo", "Lucía/Fotos"), ServiceActions.Read, [node], Ct);

        AssertDenied(batch[node], DenialReason.OutOfClientGrant);
    }

    [Fact]
    public async Task A_Node_moved_out_of_the_grant_has_no_effective_actions()
    {
        var rig = MovedOutOfTheGrant();

        Assert.Empty(await rig.Service.GetEffectiveActionsAsync(Granted("pablo", "Lucía/Fotos"), _world["Lucía/Fotos/2026"], Ct));
    }

    private sealed class Reach(Guid root) : IDeviceReachContributor
    {
        public Task<IReadOnlyCollection<Guid>> GetReachRootsAsync(Guid deviceId, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<Guid>>([root]);
    }

    [Fact]
    public async Task A_Node_moved_out_of_the_Device_reach_during_the_decision_is_denied()
    {
        _world.Grant("Lucía/Docs", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world, contributors: new Reach(_world["Lucía/Fotos"]));
        rig.Storage.AfterAncestorRead = calls =>
        {
            if (calls == 1) _world.Reparent("Lucía/Fotos/2026", "Lucía/Docs");
        };
        var user = _world.Named("pablo");
        var device = new CurrentPrincipal(PrincipalType.Device, Guid.NewGuid(), user, _world.Roles[user], null, Guid.NewGuid(), SessionKind.Device);

        AssertDenied(await Decide(rig, device, ServiceActions.Read, _world["Lucía/Fotos/2026"]), DenialReason.OutOfDeviceReach);
    }

    // ---- per-request cache (5.5) ----

    [Fact]
    public async Task A_repeated_decision_in_a_request_reads_the_facts_once_and_Clear_drops_it()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world);
        var pablo = Pwa("pablo");
        var node = _world["Lucía/Fotos"];

        AssertAllowed(await Decide(rig, pablo, ServiceActions.Read, node));
        AssertAllowed(await Decide(rig, pablo, ServiceActions.Read, node));
        Assert.Equal(1, rig.Acls.SliceCalls);

        rig.Cache.Clear();
        AssertAllowed(await Decide(rig, pablo, ServiceActions.Read, node));
        Assert.Equal(2, rig.Acls.SliceCalls);
    }

    [Fact]
    public async Task The_admin_audit_is_written_once_per_request_for_the_same_decision()
    {
        var rig = new MemoryRig(_world);
        var admin = Pwa("admin");
        var node = _world["Lucía/Fotos"];

        await Decide(rig, admin, ServiceActions.Read, node);
        await Decide(rig, admin, ServiceActions.Read, node);

        Assert.Single(rig.Audit.Records);
    }

    [Fact]
    public async Task The_group_membership_is_read_once_per_request_for_different_Nodes()
    {
        var rig = new MemoryRig(_world);
        var pablo = Pwa("pablo");

        await Decide(rig, pablo, ServiceActions.Read, _world["Lucía/Fotos"]);
        await Decide(rig, pablo, ServiceActions.Read, _world["Lucía/Docs"]);

        Assert.Equal(2, rig.Acls.SliceCalls);
        Assert.Equal(1, rig.Groups.ListCalls);
    }
}
