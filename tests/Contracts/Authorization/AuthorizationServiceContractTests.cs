using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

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

    private CurrentPrincipal OAuth(string user) => Principal(user, SessionKind.OAuthClient);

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
}
