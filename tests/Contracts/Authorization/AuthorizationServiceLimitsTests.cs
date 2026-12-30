using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;
using ServiceActions = DeviceCloud.Authorization.Contracts.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// Limits of Tokens, Devices and OAuth clients over the real <see cref="DeviceCloud.Authorization.Application.AuthorizationService"/> (issue 0078,
/// authorization.md 5.1 step 3 and tables 5.2): the filters intersect with the ACL of the owner user, and the admin and superadmin bases only
/// exist in a Pwa session. In-memory ports, no database.
/// </summary>
public sealed class AuthorizationServiceLimitsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private sealed class Contributor(Func<Guid, IReadOnlyCollection<Guid>> roots) : IDeviceReachContributor
    {
        public List<Guid> Asked { get; } = [];

        public Task<IReadOnlyCollection<Guid>> GetReachRootsAsync(Guid deviceId, CancellationToken ct)
        {
            Asked.Add(deviceId);
            return Task.FromResult(roots(deviceId));
        }
    }

    private CurrentPrincipal Pwa(string user) => Session(user, SessionKind.Pwa);

    /// <summary>An OAuthClient Session whose grant covers every Node of the world and every action.</summary>
    private CurrentPrincipal OAuth(string user) =>
        Session(user, SessionKind.OAuthClient) with { Scope = new TokenScope(_world.Nodes.Select(n => n.Id).ToList(), ServiceActions.All.ToList()) };

    private CurrentPrincipal Session(string user, SessionKind kind)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), kind);
    }

    private CurrentPrincipal DeviceOf(string user, Guid deviceId)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.Device, deviceId, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Device);
    }

    private CurrentPrincipal TokenOf(string user, string[] scopePaths, params string[] actions)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), id, _world.Roles[id],
            new TokenScope(scopePaths.Select(p => _world[p]).ToList(), actions), null, null);
    }

    private static async Task<AuthorizationDecision> Decide(MemoryRig rig, CurrentPrincipal p, string action, Guid node) =>
        await rig.Service.AuthorizeAsync(p, action, node, Ct);

    private static void AssertDenied(AuthorizationDecision decision, DenialReason reason) =>
        Assert.Equal(reason, Assert.IsType<AuthorizationDecision.Denied>(decision).Reason);

    private static AuthorizationDecision.Allowed AssertAllowed(AuthorizationDecision decision) =>
        Assert.IsType<AuthorizationDecision.Allowed>(decision);

    private Contributor Reaching(Guid deviceId, params string[] paths) =>
        new(id => id == deviceId ? paths.Select(p => _world[p]).ToArray() : []);

    // ---- Token: intersection with its owner ----

    [Fact]
    public async Task A_Token_does_not_exceed_its_owner()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), Actions.Read);
        var rig = new MemoryRig(_world);
        var token = TokenOf("pablo", ["Lucía/Fotos"], ServiceActions.Read, ServiceActions.Write);

        AssertDenied(await Decide(rig, token, ServiceActions.Write, _world["Lucía/Fotos"]), DenialReason.NotGrantedByAce);
        Assert.Equal(DecisionBasis.Acl, AssertAllowed(await Decide(rig, token, ServiceActions.Read, _world["Lucía/Fotos/2026"])).Basis);
    }

    [Fact]
    public async Task A_Token_never_exceeds_its_scope_even_if_its_owner_may()
    {
        var rig = new MemoryRig(_world);
        var token = TokenOf("lucia", ["Lucía/Fotos"], ServiceActions.Read);

        AssertDenied(await Decide(rig, token, ServiceActions.Write, _world["Lucía/Fotos"]), DenialReason.OutOfTokenScope);
        AssertDenied(await Decide(rig, token, ServiceActions.Read, _world["Lucía/Docs"]), DenialReason.OutOfTokenScope);
        AssertAllowed(await Decide(rig, token, ServiceActions.Read, _world["Lucía/Fotos/2026"]));
    }

    [Fact]
    public async Task The_sensitive_actions_are_denied_before_the_ACL_and_the_scope_are_read()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), (Actions)1023);
        var rig = new MemoryRig(_world);
        var token = TokenOf("pablo", ["Lucía/Docs"], ServiceActions.Share, ServiceActions.Admin, ServiceActions.TokenIssue);

        foreach (var action in new[] { ServiceActions.Share, ServiceActions.Admin, ServiceActions.TokenIssue })
            AssertDenied(await Decide(rig, token, action, _world["Lucía/Fotos"]), DenialReason.SensitiveActionNotAllowed);
    }

    // ---- Device reach and IDeviceReachContributor ----

    [Fact]
    public async Task A_Device_outside_its_reach_is_denied_without_a_contributor()
    {
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, DeviceOf("lucia", AuthorizationWorld.LuciaDevice), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.OutOfDeviceReach);
    }

    [Fact]
    public async Task A_contributor_extends_the_reach_of_the_Device_and_the_user_ACL_still_applies()
    {
        var device = Guid.NewGuid();
        var contributor = Reaching(device, "Lucía/Fotos");
        var rig = new MemoryRig(_world, null, contributor);

        var allowed = AssertAllowed(await Decide(rig, DeviceOf("lucia", device), ServiceActions.Write, _world["Lucía/Fotos/2026"]));
        Assert.Equal(DecisionBasis.Owner, allowed.Basis);
        AssertDenied(await Decide(rig, DeviceOf("lucia", device), ServiceActions.Read, _world["Lucía/Docs"]), DenialReason.OutOfDeviceReach);
        Assert.Contains(device, contributor.Asked);
    }

    [Fact]
    public async Task The_reach_of_a_Device_is_the_union_of_its_DeviceRoots_and_of_every_contributor()
    {
        var rig = new MemoryRig(_world, null, Reaching(AuthorizationWorld.LuciaDevice, "Lucía/Fotos"), Reaching(AuthorizationWorld.LuciaDevice, "Lucía/Docs"));
        var device = DeviceOf("lucia", AuthorizationWorld.LuciaDevice);

        AssertAllowed(await Decide(rig, device, ServiceActions.Write, _world["Lucía/Móvil/DCIM"]));
        AssertAllowed(await Decide(rig, device, ServiceActions.Write, _world["Lucía/Fotos"]));
        AssertAllowed(await Decide(rig, device, ServiceActions.Write, _world["Lucía/Docs"]));
    }

    [Fact]
    public async Task A_contributor_for_another_Device_adds_nothing()
    {
        var rig = new MemoryRig(_world, null, Reaching(Guid.NewGuid(), "Lucía/Fotos"));

        AssertDenied(await Decide(rig, DeviceOf("lucia", AuthorizationWorld.LuciaDevice), ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.OutOfDeviceReach);
    }

    [Fact]
    public async Task A_contributor_does_not_give_access_the_user_does_not_have()
    {
        var device = Guid.NewGuid();
        var rig = new MemoryRig(_world, null, Reaching(device, "Lucía/Fotos"));

        AssertDenied(await Decide(rig, DeviceOf("pablo", device), ServiceActions.Write, _world["Lucía/Fotos"]), DenialReason.NoAce);
    }

    [Fact]
    public async Task A_contributor_does_not_open_the_sensitive_actions()
    {
        var device = Guid.NewGuid();
        var rig = new MemoryRig(_world, null, Reaching(device, "Lucía/Fotos"));

        AssertDenied(await Decide(rig, DeviceOf("lucia", device), ServiceActions.Share, _world["Lucía/Fotos"]), DenialReason.SensitiveActionNotAllowed);
    }

    // ---- OAuth client ----

    [Fact]
    public async Task An_OAuth_client_session_acts_as_its_user_except_for_the_sensitive_actions()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), (Actions)1023);
        var rig = new MemoryRig(_world);

        AssertDenied(await Decide(rig, OAuth("pablo"), ServiceActions.Share, _world["Lucía/Fotos"]), DenialReason.SensitiveActionNotAllowed);
        AssertAllowed(await Decide(rig, OAuth("pablo"), ServiceActions.Read, _world["Lucía/Fotos"]));
    }

    [Fact]
    public async Task A_superadmin_in_an_OAuth_client_session_is_stopped_by_the_grant_and_not_audited()
    {
        var rig = new MemoryRig(_world);
        var client = Session("root", SessionKind.OAuthClient) with { Scope = new TokenScope([_world["Root/Carpeta"]], [ServiceActions.Read]) };

        AssertDenied(await Decide(rig, client, ServiceActions.Read, _world["Lucía/Fotos"]), DenialReason.OutOfClientGrant);
        Assert.Empty(rig.Audit.Records);
    }

    // ---- admin: the assignment only exists in a Pwa session ----

    [Fact]
    public async Task An_admin_is_a_manager_only_in_a_Pwa_session()
    {
        var device = Guid.NewGuid();
        var rig = new MemoryRig(_world, null, Reaching(device, "Lucía/Fotos"));
        var fotos = _world["Lucía/Fotos"];

        Assert.Equal(DecisionBasis.AdminAssignment, AssertAllowed(await Decide(rig, Pwa("admin"), ServiceActions.Read, fotos)).Basis);
        var audited = rig.Audit.Records.Count;

        AssertDenied(await Decide(rig, TokenOf("admin", ["Lucía/Fotos"], ServiceActions.Read), ServiceActions.Read, fotos), DenialReason.NoAce);
        AssertDenied(await Decide(rig, OAuth("admin"), ServiceActions.Read, fotos), DenialReason.NoAce);
        AssertDenied(await Decide(rig, DeviceOf("admin", device), ServiceActions.Read, fotos), DenialReason.NoAce);
        Assert.Equal(audited, rig.Audit.Records.Count);
    }

    [Fact]
    public async Task An_admin_Token_Device_and_OAuth_session_still_use_ownership_and_ACEs()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("admin")), Actions.Read);
        var device = Guid.NewGuid();
        var rig = new MemoryRig(_world, null, Reaching(device, "Lucía/Fotos"));
        var fotos = _world["Lucía/Fotos"];

        Assert.Equal(DecisionBasis.Acl, AssertAllowed(await Decide(rig, TokenOf("admin", ["Lucía/Fotos"], ServiceActions.Read), ServiceActions.Read, fotos)).Basis);
        Assert.Equal(DecisionBasis.Acl, AssertAllowed(await Decide(rig, OAuth("admin"), ServiceActions.Read, fotos)).Basis);
        Assert.Equal(DecisionBasis.Acl, AssertAllowed(await Decide(rig, DeviceOf("admin", device), ServiceActions.Read, fotos)).Basis);
        Assert.Equal(DecisionBasis.Owner, AssertAllowed(await Decide(rig, TokenOf("admin", ["Admin/Docs"], ServiceActions.Write), ServiceActions.Write, _world["Admin/Docs"])).Basis);
    }

    // ---- superadmin: Q70 ----

    [Fact]
    public async Task A_superadmin_is_ordinary_in_a_Token_an_OAuth_client_session_and_a_Device_and_is_not_audited()
    {
        var device = Guid.NewGuid();
        var rig = new MemoryRig(_world, null, Reaching(device, "Lucía/Fotos"));
        var fotos = _world["Lucía/Fotos"];

        AssertDenied(await Decide(rig, TokenOf("root", ["Lucía/Fotos"], ServiceActions.Read), ServiceActions.Read, fotos), DenialReason.NoAce);
        AssertDenied(await Decide(rig, OAuth("root"), ServiceActions.Read, fotos), DenialReason.NoAce);
        AssertDenied(await Decide(rig, DeviceOf("root", device), ServiceActions.Read, fotos), DenialReason.NoAce);
        Assert.Empty(rig.Audit.Records);
    }

    [Fact]
    public async Task A_superadmin_in_a_Pwa_session_is_audited()
    {
        var rig = new MemoryRig(_world);

        Assert.True(AssertAllowed(await Decide(rig, Pwa("root"), ServiceActions.Read, _world["Lucía/Fotos"])).AuditAsSuperadmin);
    }

    [Fact]
    public async Task A_superadmin_Token_with_an_ACE_is_allowed_through_the_ACL_without_superadmin_audit()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("root")), Actions.Read);
        var rig = new MemoryRig(_world);
        var token = TokenOf("root", ["Lucía/Fotos"], ServiceActions.Read);

        var allowed = AssertAllowed(await Decide(rig, token, ServiceActions.Read, _world["Lucía/Fotos/2026"]));

        Assert.Equal(DecisionBasis.Acl, allowed.Basis);
        Assert.False(allowed.AuditAsSuperadmin);
        Assert.Empty(rig.Audit.Records);
    }
}
