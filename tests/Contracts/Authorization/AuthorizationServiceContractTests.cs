using DeviceCloud.Authorization.Contracts;
using AcePrincipal = DeviceCloud.Authorization.Domain.AcePrincipal;
using AdminTargetType = DeviceCloud.Authorization.Domain.AdminTargetType;
using DeviceCloud.Identity.Contracts;
using DomainActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// Suite of <see cref="IAuthorizationService"/> (ADR-0017, issue 0049): the truth table of storage.md 5.1 that E3 keeps (issue 0077 inherits it
/// with the ACL implementation). An implementation only builds its service over the <see cref="AuthorizationWorld"/>.
/// </summary>
public abstract class AuthorizationServiceContractTests
{
    protected abstract Task<IAuthorizationService> CreateAsync(AuthorizationWorld world);

    private static readonly CancellationToken Ct = CancellationToken.None;

    private AuthorizationWorld World { get; } = AuthorizationWorld.Standard();

    private async Task<AuthorizationDecision> Decide(CurrentPrincipal principal, string action, string path)
    {
        var service = await CreateAsync(World);
        return await service.AuthorizeAsync(principal, action, World[path], Ct);
    }

    private static void AssertAllowed(AuthorizationDecision decision, bool audit = false) =>
        Assert.Equal(audit, Assert.IsType<AuthorizationDecision.Allowed>(decision).AuditAsSuperadmin);

    private static void AssertDenied(AuthorizationDecision decision, DenialReason? reason = null)
    {
        var denied = Assert.IsType<AuthorizationDecision.Denied>(decision);
        if (reason is not null)
            Assert.Equal(reason, denied.Reason);
    }

    // ---- principals (as the inbound adapters build them from the claims, identity.md 3.4) ----

    private CurrentPrincipal Pwa(string user) => Principal(user, SessionKind.Pwa);

    /// <summary>An OAuthClient Session whose grant covers every Node of the world and every action, sensitive ones included.</summary>
    private CurrentPrincipal OAuth(string user) =>
        Principal(user, SessionKind.OAuthClient) with { Scope = new TokenScope(World.Nodes.Select(n => n.Id).ToList(), NodeActions.All.ToList()) };

    private CurrentPrincipal Granted(string user, string[] scopePaths, params string[] actions) =>
        Principal(user, SessionKind.OAuthClient) with { Scope = new TokenScope(scopePaths.Select(p => World[p]).ToList(), actions) };

    private CurrentPrincipal Principal(string user, SessionKind kind)
    {
        var id = World.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, World.Roles[id] switch
        {
            GlobalRole.Admin => GlobalRole.Admin,
            GlobalRole.Superadmin => GlobalRole.Superadmin,
            _ => GlobalRole.User,
        }, null, Guid.NewGuid(), kind);
    }

    private CurrentPrincipal DevicePrincipal(string user, Guid deviceId)
    {
        var id = World.Named(user);
        return new CurrentPrincipal(PrincipalType.Device, deviceId, id, World.Roles[id], null, Guid.NewGuid(), SessionKind.Device);
    }

    private CurrentPrincipal Token(string user, string[] scopePaths, string[] actions)
    {
        var id = World.Named(user);
        return new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), id, World.Roles[id],
            new TokenScope(scopePaths.Select(p => World[p]).ToList(), actions), null, null);
    }

    private static string[] Sensitive => [NodeActions.Share, NodeActions.Admin, NodeActions.TokenIssue];

    private static string[] Ordinary => NodeActions.All.Except(Sensitive).ToArray();

    public static TheoryData<string> AllActions() => new(NodeActions.All);

    public static TheoryData<string> SensitiveActions() => new(NodeActions.All.Where(NodeActions.IsSensitive));

    public static TheoryData<string> OrdinaryActions() => new(NodeActions.All.Where(a => !NodeActions.IsSensitive(a)));

    // ---- owner, other users and unknown Nodes ----

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task The_owner_can_do_everything_in_their_Space(string action)
    {
        foreach (var path in new[] { "Lucía", "Lucía/Fotos", "Lucía/Fotos/2026/a.jpg", "Lucía/Móvil/DCIM" })
            AssertAllowed(await Decide(Pwa("lucia"), action, path));
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task A_user_without_relation_to_the_Space_is_denied(string action)
    {
        AssertDenied(await Decide(Pwa("pablo"), action, "Lucía/Fotos"));
        AssertDenied(await Decide(Pwa("pablo"), action, "Lucía"));
    }

    [Fact]
    public async Task An_unknown_Node_is_denied_as_not_found()
    {
        var service = await CreateAsync(World);

        AssertDenied(await service.AuthorizeAsync(Pwa("lucia"), NodeActions.Read, World.UnknownNode, Ct), DenialReason.NodeNotFound);
        AssertDenied(await service.AuthorizeAsync(Pwa("root"), NodeActions.Read, World.UnknownNode, Ct), DenialReason.NodeNotFound);
    }

    [Fact]
    public async Task An_action_outside_the_catalogue_is_a_programming_error()
    {
        var service = await CreateAsync(World);

        await Assert.ThrowsAsync<ArgumentException>(() => service.AuthorizeAsync(Pwa("lucia"), "obliterate", World["Lucía/Fotos"], Ct));
    }

    // ---- Tokens ----

    [Fact]
    public async Task A_Token_cannot_use_an_action_outside_its_ScopeActions()
    {
        var token = Token("lucia", ["Lucía/Fotos"], [NodeActions.Read]);

        AssertDenied(await Decide(token, NodeActions.Write, "Lucía/Fotos"), DenialReason.OutOfTokenScope);
    }

    [Fact]
    public async Task A_Token_cannot_reach_a_sibling_folder_outside_its_ScopeNodeIds()
    {
        var token = Token("lucia", ["Lucía/Fotos"], [NodeActions.Read]);

        AssertDenied(await Decide(token, NodeActions.Read, "Lucía/Docs"), DenialReason.OutOfTokenScope);
        AssertDenied(await Decide(token, NodeActions.Read, "Lucía"), DenialReason.OutOfTokenScope);
    }

    [Fact]
    public async Task A_Token_reaches_the_subtree_of_its_scope_with_its_actions()
    {
        var token = Token("lucia", ["Lucía/Fotos"], [NodeActions.Read]);

        AssertAllowed(await Decide(token, NodeActions.Read, "Lucía/Fotos"));
        AssertAllowed(await Decide(token, NodeActions.Read, "Lucía/Fotos/2026/a.jpg"));
    }

    [Fact]
    public async Task A_Token_is_also_limited_by_its_user()
    {
        // pablo's Token scoped on lucia's folder: the scope allows it, pablo does not.
        var token = Token("pablo", ["Lucía/Fotos"], [NodeActions.Read]);

        AssertDenied(await Decide(token, NodeActions.Read, "Lucía/Fotos/2026/a.jpg"), DenialReason.NoAce);
    }

    [Fact]
    public async Task A_Token_with_an_unknown_scopeNodeId_grants_nothing()
    {
        var world = World;
        var service = await CreateAsync(world);
        var user = world.Named("lucia");
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), user, GlobalRole.User,
            new TokenScope([Guid.NewGuid()], [.. NodeActions.All]), null, null);

        foreach (var path in new[] { "Lucía", "Lucía/Fotos", "Pablo/Fotos" })
            AssertDenied(await service.AuthorizeAsync(token, NodeActions.Read, world[path], Ct), DenialReason.OutOfTokenScope);
    }

    [Fact]
    public async Task A_Token_with_an_unknown_scopeNodeId_still_uses_its_other_scopes()
    {
        var service = await CreateAsync(World);
        var user = World.Named("lucia");
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), user, GlobalRole.User,
            new TokenScope([Guid.NewGuid(), World["Lucía/Fotos"]], [NodeActions.Read]), null, null);

        AssertAllowed(await service.AuthorizeAsync(token, NodeActions.Read, World["Lucía/Fotos/2026"], Ct));
        AssertDenied(await service.AuthorizeAsync(token, NodeActions.Read, World["Lucía/Docs"], Ct), DenialReason.OutOfTokenScope);
    }

    [Fact]
    public async Task A_Token_without_a_scope_is_denied()
    {
        var user = World.Named("lucia");
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), user, GlobalRole.User, null, null, null);

        AssertDenied(await Decide(token, NodeActions.Read, "Lucía/Fotos"), DenialReason.OutOfTokenScope);
    }

    [Theory]
    [MemberData(nameof(SensitiveActions))]
    public async Task A_Token_never_exercises_a_sensitive_action_even_if_its_scope_lists_it(string action)
    {
        var token = Token("lucia", ["Lucía/Fotos"], [.. NodeActions.All]);

        AssertDenied(await Decide(token, action, "Lucía/Fotos"), DenialReason.SensitiveActionNotAllowed);
    }

    [Fact]
    public async Task A_superadmin_Token_is_limited_by_its_scope()
    {
        var token = Token("root", ["Lucía/Fotos"], [NodeActions.Read]);

        // Q70 (deliberate change of 0077): the superadmin privilege only exists in a Pwa session; a Token is resolved by ACL like any user.
        AssertDenied(await Decide(token, NodeActions.Read, "Lucía/Fotos/2026"), DenialReason.NoAce);
        AssertDenied(await Decide(token, NodeActions.Read, "Lucía/Docs"), DenialReason.OutOfTokenScope);
        AssertDenied(await Decide(token, NodeActions.Write, "Lucía/Fotos"), DenialReason.OutOfTokenScope);
    }

    // ---- Devices ----

    [Fact]
    public async Task A_Device_is_denied_outside_its_DeviceRoot()
    {
        var device = DevicePrincipal("lucia", AuthorizationWorld.LuciaDevice);

        AssertDenied(await Decide(device, NodeActions.Write, "Lucía/Fotos"), DenialReason.OutOfDeviceReach);
        AssertDenied(await Decide(device, NodeActions.Read, "Lucía"), DenialReason.OutOfDeviceReach);
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task A_Device_acts_as_its_user_inside_its_DeviceRoot(string action)
    {
        var device = DevicePrincipal("lucia", AuthorizationWorld.LuciaDevice);

        AssertAllowed(await Decide(device, action, "Lucía/Móvil/DCIM"));
        AssertAllowed(await Decide(device, action, "Lucía/Móvil"));
    }

    [Theory]
    [MemberData(nameof(SensitiveActions))]
    public async Task A_Device_never_shares_or_administers_not_even_its_DeviceRoot(string action)
    {
        var device = DevicePrincipal("lucia", AuthorizationWorld.LuciaDevice);

        AssertDenied(await Decide(device, action, "Lucía/Móvil"), DenialReason.SensitiveActionNotAllowed);
        AssertDenied(await Decide(device, action, "Lucía/Móvil/DCIM"), DenialReason.SensitiveActionNotAllowed);
    }

    [Fact]
    public async Task A_Device_without_a_DeviceRoot_reaches_nothing()
    {
        var device = DevicePrincipal("lucia", Guid.NewGuid());

        AssertDenied(await Decide(device, NodeActions.Read, "Lucía/Móvil/DCIM"), DenialReason.OutOfDeviceReach);
    }

    [Fact]
    public async Task A_Device_cannot_read_the_DeviceRoot_of_another_Device()
    {
        // A Device that is not the one that owns the DeviceRoot cannot read it, whoever its user is.
        var device = DevicePrincipal("pablo", Guid.NewGuid());

        AssertDenied(await Decide(device, NodeActions.Read, "Lucía/Móvil"));
    }

    // ---- OAuth clients ----

    [Theory]
    [MemberData(nameof(SensitiveActions))]
    public async Task An_OAuth_client_never_shares_or_administers(string action)
    {
        AssertDenied(await Decide(OAuth("lucia"), action, "Lucía/Fotos"), DenialReason.SensitiveActionNotAllowed);
        AssertDenied(await Decide(OAuth("root"), action, "Lucía/Fotos"), DenialReason.SensitiveActionNotAllowed);
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task An_OAuth_client_acts_as_its_user_for_the_rest(string action)
    {
        AssertAllowed(await Decide(OAuth("lucia"), action, "Lucía/Fotos"));
        AssertDenied(await Decide(OAuth("pablo"), action, "Lucía/Fotos"));
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task The_superadmin_privilege_does_not_exist_outside_a_Pwa_session(string action)
    {
        AssertDenied(await Decide(OAuth("root"), action, "Lucía/Fotos"), DenialReason.NoAce);
        AssertAllowed(await Decide(OAuth("root"), action, "Root/Carpeta"));
    }

    // ---- the client grant (authorization.md 16.1, issue 0262) ----

    [Fact]
    public async Task An_OAuth_client_reads_inside_its_grant_as_the_owner()
    {
        AllowedWith(await Decide(Granted("lucia", ["Lucía/Fotos"], NodeActions.Read), NodeActions.Read, "Lucía/Fotos/2026"), DecisionBasis.Owner);
    }

    [Fact]
    public async Task An_OAuth_client_is_stopped_outside_the_actions_and_outside_the_folders_of_its_grant()
    {
        var client = Granted("lucia", ["Lucía/Fotos"], NodeActions.Read);

        AssertDenied(await Decide(client, NodeActions.Write, "Lucía/Fotos"), DenialReason.OutOfClientGrant);
        AssertDenied(await Decide(client, NodeActions.Read, "Lucía/Docs"), DenialReason.OutOfClientGrant);
    }

    [Fact]
    public async Task The_grant_never_gives_more_than_the_user_has()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read);

        AssertDenied(await Decide(Granted("pablo", ["Lucía/Fotos"], NodeActions.Read, NodeActions.Write), NodeActions.Write, "Lucía/Fotos"),
            DenialReason.NotGrantedByAce);
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task An_OAuth_session_without_a_grant_reaches_nothing(string action)
    {
        var none = Principal("lucia", SessionKind.OAuthClient);
        var empty = none with { SessionId = Guid.NewGuid(), Scope = new TokenScope([], []) };
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);

        AssertDenied(await service.AuthorizeAsync(none, action, World["Lucía/Fotos"], Ct), DenialReason.OutOfClientGrant);
        AssertDenied(await service.AuthorizeAsync(empty, action, World["Lucía/Fotos"], Ct), DenialReason.OutOfClientGrant);
        Assert.Empty(await queries.GetEffectiveActionsAsync(none, World["Lucía/Fotos"], Ct));
    }

    // ---- superadmin and admin ----

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task The_superadmin_can_do_everything_and_is_audited_in_a_Space_that_is_not_theirs(string action)
    {
        AssertAllowed(await Decide(Pwa("root"), action, "Lucía/Fotos"), audit: true);
        AssertAllowed(await Decide(Pwa("root"), action, "Admin2/Carpeta"), audit: true);
        AssertAllowed(await Decide(Pwa("root"), action, "Root/Carpeta"), audit: false);
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task An_admin_manages_their_own_Space_and_the_Spaces_of_the_users_assigned_to_them(string action)
    {
        // Deliberate change of 0077 (provisional rule 6 removed, Q53): only the Spaces of assigned users; pablo is not assigned to admin.
        AssertAllowed(await Decide(Pwa("admin"), action, "Admin/Docs"));
        AssertAllowed(await Decide(Pwa("admin"), action, "Lucía/Fotos"));
        AssertDenied(await Decide(Pwa("admin"), action, "Pablo/Fotos"), DenialReason.NoAce);
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task An_admin_has_no_access_to_the_Space_of_another_admin_or_of_a_superadmin(string action)
    {
        AssertDenied(await Decide(Pwa("admin"), action, "Admin2/Carpeta"));
        AssertDenied(await Decide(Pwa("admin"), action, "Root/Carpeta"));
    }

    [Fact]
    public async Task An_admin_is_still_limited_by_the_filters_of_their_principal_type()
    {
        var admin = World.Named("admin");
        var token = new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), admin, GlobalRole.Admin,
            new TokenScope([World["Lucía/Fotos"]], [NodeActions.Read]), null, null);
        var service = await CreateAsync(World);

        // Q70 (deliberate change of 0077): the assignment only counts in a Pwa session, so the admin Token has no ACE on lucia's Space.
        AssertDenied(await service.AuthorizeAsync(token, NodeActions.Read, World["Lucía/Fotos"], Ct), DenialReason.NoAce);
        AssertDenied(await service.AuthorizeAsync(token, NodeActions.Read, World["Lucía/Docs"], Ct), DenialReason.OutOfTokenScope);
        AssertDenied(await Decide(OAuth("admin"), NodeActions.Admin, "Lucía/Fotos"), DenialReason.SensitiveActionNotAllowed);
    }

    // ---- tables C and D of authorization.md 5.2 (ACL at the deciding Node, inheritance), issue 0092 ----

    private static AuthorizationDecision.Allowed AllowedWith(AuthorizationDecision decision, DecisionBasis basis)
    {
        var allowed = Assert.IsType<AuthorizationDecision.Allowed>(decision);
        Assert.Equal(basis, allowed.Basis);
        return allowed;
    }

    private AcePrincipal PabloAce => AcePrincipal.User(World.Named("pablo"));

    [Fact]
    public async Task Table_C_without_any_ACE_in_the_path_is_NoAce()
    {
        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026/a.jpg"), DenialReason.NoAce);
    }

    [Fact]
    public async Task Table_C_an_ACE_with_a_in_Deny_is_DeniedByAce()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.None, DomainActions.Read);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.DeniedByAce);
    }

    [Fact]
    public async Task Table_C_an_individual_allow_overrides_a_group_deny()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read);
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.None, DomainActions.Read);

        AllowedWith(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DecisionBasis.Acl);
    }

    [Fact]
    public async Task Table_C_an_individual_ACE_that_does_not_mention_a_decides_over_the_group_grant()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Write);
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.Read);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.NotGrantedByAce);
    }

    [Fact]
    public async Task Table_C_among_groups_deny_wins()
    {
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.Read);
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.None, DomainActions.Read);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.DeniedByAce);
    }

    [Fact]
    public async Task Table_C_a_group_grant_without_group_deny_allows()
    {
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.Read);
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.Write);

        AllowedWith(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DecisionBasis.Acl);
    }

    [Fact]
    public async Task Table_C_group_ACEs_that_do_not_mention_a_are_NotGrantedByAce()
    {
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("pablo")), DomainActions.Write);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.NotGrantedByAce);
    }

    [Fact]
    public async Task Table_C_an_ACE_of_a_group_the_user_does_not_belong_to_does_not_count()
    {
        World.Grant("Lucía/Fotos", AcePrincipal.Group(World.Group("admin")), DomainActions.Read);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.NoAce);
    }

    [Fact]
    public async Task Table_D_an_ancestor_ACE_is_inherited_when_nothing_closer_exists()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read);

        AllowedWith(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026/a.jpg"), DecisionBasis.Acl);
    }

    [Fact]
    public async Task Table_D_the_closest_Node_wins_even_if_the_ancestor_one_is_individual()
    {
        World.Grant("Lucía", PabloAce, DomainActions.Read);
        World.Grant("Lucía/Fotos/2026", AcePrincipal.Group(World.Group("pablo")), DomainActions.None, DomainActions.Read);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026/a.jpg"), DenialReason.DeniedByAce);
    }

    [Fact]
    public async Task Table_D_a_child_ACE_that_does_not_mention_a_is_a_total_override()
    {
        World.Grant("Lucía", PabloAce, DomainActions.Read);
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Write);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026"), DenialReason.NotGrantedByAce);
    }

    [Fact]
    public async Task Table_D_a_no_inheritance_mark_hides_an_ancestor_ACE()
    {
        World.Grant("Lucía", PabloAce, DomainActions.Read);
        World.Cut("Lucía/Fotos");

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026"), DenialReason.NoAce);
    }

    [Fact]
    public async Task Table_D_a_no_inheritance_mark_with_an_own_ACE_decides_with_it()
    {
        World.Grant("Lucía", PabloAce, DomainActions.None, DomainActions.Read);
        World.Cut("Lucía/Fotos");
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read);

        AllowedWith(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos/2026"), DecisionBasis.Acl);
    }

    [Fact]
    public async Task Table_D_the_mark_only_affects_the_ACL_not_the_owner_the_superadmin_or_the_assigned_admin()
    {
        World.Cut("Lucía/Fotos");

        AllowedWith(await Decide(Pwa("lucia"), NodeActions.Read, "Lucía/Fotos/2026"), DecisionBasis.Owner);
        AllowedWith(await Decide(Pwa("root"), NodeActions.Read, "Lucía/Fotos/2026"), DecisionBasis.Superadmin);
        AllowedWith(await Decide(Pwa("admin"), NodeActions.Read, "Lucía/Fotos/2026"), DecisionBasis.AdminAssignment);
    }

    // ---- Basis (additive contract) ----

    [Fact]
    public async Task The_basis_of_every_kind_of_decision_is_the_one_of_table_B()
    {
        AllowedWith(await Decide(Pwa("lucia"), NodeActions.Admin, "Lucía/Fotos"), DecisionBasis.Owner);
        AllowedWith(await Decide(Pwa("root"), NodeActions.Admin, "Root/Carpeta"), DecisionBasis.Owner);
        AllowedWith(await Decide(Pwa("root"), NodeActions.Admin, "Lucía/Fotos"), DecisionBasis.Superadmin);
        AllowedWith(await Decide(Pwa("admin"), NodeActions.Admin, "Lucía/Fotos"), DecisionBasis.AdminAssignment);
        AllowedWith(await Decide(Pwa("admin"), NodeActions.Admin, "Admin/Docs"), DecisionBasis.Owner);
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task Table_B_a_Token_an_OAuth_session_or_a_Device_of_a_superadmin_never_get_the_Superadmin_basis(string action)
    {
        var token = Token("root", ["Lucía/Fotos", "Root/Carpeta"], Ordinary);
        var device = DevicePrincipal("root", AuthorizationWorld.LuciaDevice);
        var service = await CreateAsync(World);

        foreach (var principal in new[] { token, OAuth("root"), device })
        foreach (var path in new[] { "Lucía/Fotos", "Root/Carpeta", "Lucía/Móvil/DCIM" })
        {
            var decision = await service.AuthorizeAsync(principal, action, World[path], Ct);
            if (decision is AuthorizationDecision.Allowed allowed)
            {
                Assert.NotEqual(DecisionBasis.Superadmin, allowed.Basis);
                Assert.False(allowed.AuditAsSuperadmin);
            }
        }
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task Table_B_a_Token_an_OAuth_session_or_a_Device_of_an_assigned_admin_never_get_the_AdminAssignment_basis(string action)
    {
        var token = Token("admin", ["Lucía/Fotos"], Ordinary);
        var device = DevicePrincipal("admin", AuthorizationWorld.LuciaDevice);
        var service = await CreateAsync(World);

        foreach (var principal in new[] { token, OAuth("admin"), device })
        foreach (var path in new[] { "Lucía/Fotos", "Admin/Docs", "Lucía/Móvil/DCIM" })
        {
            var decision = await service.AuthorizeAsync(principal, action, World[path], Ct);
            if (decision is AuthorizationDecision.Allowed allowed)
                Assert.NotEqual(DecisionBasis.AdminAssignment, allowed.Basis);
        }
    }

    [Fact]
    public async Task An_assignment_over_the_Space_gives_the_AdminAssignment_basis()
    {
        World.Assignments.Add((World.Named("admin2"), AdminTargetType.Space, World.Get(World["Pablo"]).SpaceId));

        AllowedWith(await Decide(Pwa("admin2"), NodeActions.Read, "Pablo/Fotos"), DecisionBasis.AdminAssignment);
    }

    // ---- default deny ----

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task Default_deny_a_user_with_no_relation_to_a_Space_gets_nothing_in_any_Node(string action)
    {
        var service = await CreateAsync(World);

        foreach (var node in World.Nodes.Where(n => World.SpaceOwners[n.SpaceId] != World.Named("pablo")))
            AssertDenied(await service.AuthorizeAsync(Pwa("pablo"), action, node.Id, Ct), DenialReason.NoAce);
    }

    [Fact]
    public async Task Default_deny_ACEs_for_others_do_not_leak_to_a_third_user()
    {
        World.Grant("Lucía/Fotos", AcePrincipal.User(World.Named("admin2")), DomainActions.Read | DomainActions.Write);

        AssertDenied(await Decide(Pwa("pablo"), NodeActions.Read, "Lucía/Fotos"), DenialReason.NoAce);
    }

    // ---- GetEffectiveActionsAsync is coherent with AuthorizeAsync (additive contract) ----

    [Fact]
    public async Task GetEffectiveActions_is_the_set_of_actions_AuthorizeAsync_allows()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read | DomainActions.Write);
        World.Grant("Lucía/Fotos/2026", PabloAce, DomainActions.Read, DomainActions.Write);
        World.Cut("Lucía/Docs");
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);

        var principals = new[]
        {
            Pwa("lucia"), Pwa("pablo"), Pwa("admin"), Pwa("admin2"), Pwa("root"), OAuth("pablo"), OAuth("root"),
            Granted("lucia", ["Lucía/Fotos"], NodeActions.Read), Principal("lucia", SessionKind.OAuthClient),
            DevicePrincipal("lucia", AuthorizationWorld.LuciaDevice),
            Token("pablo", ["Lucía/Fotos"], [NodeActions.Read, NodeActions.Write]),
            Token("root", ["Lucía/Fotos"], [NodeActions.Read]),
        };
        foreach (var principal in principals)
        foreach (var node in World.Nodes)
        {
            var expected = new HashSet<string>();
            foreach (var action in NodeActions.All)
                if (await service.AuthorizeAsync(principal, action, node.Id, Ct) is AuthorizationDecision.Allowed)
                    expected.Add(action);

            var effective = await queries.GetEffectiveActionsAsync(principal, node.Id, Ct);

            Assert.True(expected.SetEquals(effective),
                $"{principal.Type}/{principal.SessionKind} on {node.Name}: expected [{string.Join(',', expected.Order())}], got [{string.Join(',', effective.Order())}]");
        }
    }

    [Fact]
    public async Task GetEffectiveActions_of_an_unknown_Node_is_empty()
    {
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);

        Assert.Empty(await queries.GetEffectiveActionsAsync(Pwa("root"), World.UnknownNode, Ct));
    }

    // ---- AuthorizeManyAsync is AuthorizeAsync node by node (additive contract, issue 0094) ----

    [Fact]
    public async Task AuthorizeMany_matches_the_individual_decisions_node_by_node()
    {
        World.Grant("Lucía/Fotos", PabloAce, DomainActions.Read | DomainActions.Write);
        World.Grant("Lucía/Fotos/2026", PabloAce, DomainActions.Read, DomainActions.Write);
        World.Cut("Lucía/Docs");
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);
        var ids = World.Nodes.Select(n => n.Id).Append(World.UnknownNode).ToList();
        // The batch leaves its decisions in the cache of its service: what is expected comes from another one.
        var individual = await CreateAsync(World);

        var principals = new[]
        {
            Pwa("lucia"), Pwa("pablo"), Pwa("admin"), Pwa("admin2"), Pwa("root"), OAuth("pablo"), OAuth("root"),
            Granted("lucia", ["Lucía/Fotos"], NodeActions.Read), Principal("lucia", SessionKind.OAuthClient),
            DevicePrincipal("lucia", AuthorizationWorld.LuciaDevice),
            Token("pablo", ["Lucía/Fotos"], [NodeActions.Read, NodeActions.Write]),
            Token("root", ["Lucía/Fotos"], [NodeActions.Read]),
        };
        foreach (var principal in principals)
        foreach (var action in NodeActions.All)
        {
            var batch = await queries.AuthorizeManyAsync(principal, action, ids, Ct);

            Assert.Equal(ids.Count, batch.Count);
            foreach (var id in ids)
            {
                var expected = await individual.AuthorizeAsync(principal, action, id, Ct);
                Assert.True(batch.TryGetValue(id, out var actual), $"{principal.Type}/{principal.SessionKind} {action}: node {id} is missing");
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public async Task AuthorizeMany_of_an_unknown_Node_is_NodeNotFound_and_duplicates_collapse()
    {
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);
        var known = World.Nodes.First().Id;

        var batch = await queries.AuthorizeManyAsync(Pwa("root"), NodeActions.Read, [World.UnknownNode, known, known], Ct);

        Assert.Equal(2, batch.Count);
        Assert.Equal(new AuthorizationDecision.Denied(DenialReason.NodeNotFound), batch[World.UnknownNode]);
        Assert.Empty(await queries.AuthorizeManyAsync(Pwa("root"), NodeActions.Read, [], Ct));
    }

    [Fact]
    public async Task AuthorizeMany_with_an_unknown_action_throws()
    {
        var service = await CreateAsync(World);
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(service);

        await Assert.ThrowsAsync<ArgumentException>(() => queries.AuthorizeManyAsync(Pwa("root"), "fly", [World.Nodes.First().Id], Ct));
    }

    // ---- new readers of a destination (authorization.md 16.5, issue 0302) ----

    private async Task<(string[] Users, bool Truncated)> NewReaders(string node, string destination, int max = 200)
    {
        var queries = Assert.IsAssignableFrom<IAuthorizationQueries>(await CreateAsync(World));
        var result = await queries.GetNewReadersAsync(World[node], World[destination], max, default);
        return (result.NewReaders.Select(r => World.NameOf(r.UserId)).Order(StringComparer.Ordinal).ToArray(), result.Truncated);
    }

    private void GrantRead(string path, params string[] users)
    {
        foreach (var user in users)
            World.Grant(path, AcePrincipal.User(World.Named(user)), DomainActions.Read);
    }

    [Fact]
    public async Task A_user_with_an_ACE_on_the_destination_is_a_new_reader()
    {
        GrantRead("Lucía/Docs", "pablo");

        var (users, truncated) = await NewReaders("Lucía/Fotos/2026", "Lucía/Docs");

        Assert.Equal(["pablo"], users);
        Assert.False(truncated);
    }

    [Fact]
    public async Task Groups_expand_to_their_members_and_the_owner_the_assigned_admin_the_superadmin_and_inactive_users_do_not_count()
    {
        World.User("gone", GlobalRole.User);
        World.InactiveUsers.Add(World.Named("gone"));
        var group = World.Group("lucia", "pablo", "admin", "root", "gone");
        World.Grant("Lucía/Docs", AcePrincipal.Group(group), DomainActions.Read);
        GrantRead("Lucía/Docs", "admin2");

        var (users, _) = await NewReaders("Lucía/Fotos/2026", "Lucía/Docs");

        Assert.Equal(["admin2", "pablo"], users);
    }

    [Fact]
    public async Task Who_already_reads_the_Node_where_it_is_is_not_new_even_by_an_ACE_of_the_Node_itself()
    {
        GrantRead("Lucía/Docs", "pablo", "admin2");
        GrantRead("Lucía/Fotos", "pablo");
        GrantRead("Lucía/Fotos/2026", "admin2");

        var (users, truncated) = await NewReaders("Lucía/Fotos/2026", "Lucía/Docs");

        Assert.Empty(users);
        Assert.False(truncated);
    }

    [Fact]
    public async Task A_deny_on_the_destination_and_an_ACE_above_an_inheritance_cut_give_no_new_reader()
    {
        GrantRead("Lucía", "admin2");
        World.Cut("Lucía/Docs");
        World.Cut("Lucía/Fotos/2026");
        World.Grant("Lucía/Docs", PabloAce, DomainActions.None, DomainActions.Read);
        World.Folder("Lucía/Docs/Sub");
        GrantRead("Lucía/Docs/Sub", "root");

        var (users, _) = await NewReaders("Lucía/Fotos/2026", "Lucía/Docs/Sub");

        Assert.Empty(users);
    }

    [Fact]
    public async Task More_candidates_than_the_maximum_are_reported_as_truncated()
    {
        GrantRead("Lucía/Docs", "pablo", "admin2");

        var (users, truncated) = await NewReaders("Lucía/Fotos/2026", "Lucía/Docs", max: 1);

        Assert.Contains(Assert.Single(users), new[] { "admin2", "pablo" });
        Assert.True(truncated);
    }
}
