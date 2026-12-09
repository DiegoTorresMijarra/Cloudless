using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>
/// Reduced version of the suite of <see cref="IAuthorizationService"/> (issue 0092) for the shared fakes that the tests of other modules
/// use instead of the real service: only what every fake promises, on the root Node of each Space of <see cref="AuthorizationWorld.Standard"/>
/// (a fake only knows the Space roots): the owner, a Token of the owner acting as them, and default deny.
/// The real implementation also inherits it (<see cref="AuthorizationServiceReducedContractTestsOverMemory"/>), so the reduced suite can
/// never promise more than the full one.
/// </summary>
public abstract class AuthorizationServiceReducedContractTests
{
    /// <summary>Builds the service over the world; it must know at least the Spaces and their root Nodes.</summary>
    protected abstract Task<IAuthorizationService> CreateAsync(AuthorizationWorld world);

    private static readonly CancellationToken Ct = CancellationToken.None;

    private AuthorizationWorld World { get; } = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = World.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, World.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private CurrentPrincipal Token(string user, string rootPath, params string[] actions)
    {
        var id = World.Named(user);
        return new CurrentPrincipal(PrincipalType.Token, Guid.NewGuid(), id, World.Roles[id], new TokenScope([World[rootPath]], actions), null, null);
    }

    public static TheoryData<string> AllActions() => new(NodeActions.All);

    public static TheoryData<string> OrdinaryActions() => new(NodeActions.All.Where(a => !NodeActions.IsSensitive(a)));

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task The_owner_is_allowed_in_their_Space_with_the_Owner_basis(string action)
    {
        var service = await CreateAsync(World);

        var allowed = Assert.IsType<AuthorizationDecision.Allowed>(await service.AuthorizeAsync(Pwa("lucia"), action, World["Lucía"], Ct));

        Assert.Equal(DecisionBasis.Owner, allowed.Basis);
        Assert.False(allowed.AuditAsSuperadmin);
    }

    [Theory]
    [MemberData(nameof(OrdinaryActions))]
    public async Task A_Token_of_the_owner_acts_as_the_owner_inside_its_scope(string action)
    {
        var service = await CreateAsync(World);

        var allowed = Assert.IsType<AuthorizationDecision.Allowed>(
            await service.AuthorizeAsync(Token("lucia", "Lucía", action), action, World["Lucía"], Ct));

        Assert.Equal(DecisionBasis.Owner, allowed.Basis);
    }

    [Theory]
    [MemberData(nameof(AllActions))]
    public async Task Default_deny_a_user_who_owns_nothing_there_and_has_no_ACE_gets_nothing(string action)
    {
        var service = await CreateAsync(World);

        Assert.IsType<AuthorizationDecision.Denied>(await service.AuthorizeAsync(Pwa("pablo"), action, World["Lucía"], Ct));
        Assert.IsType<AuthorizationDecision.Denied>(await service.AuthorizeAsync(Token("pablo", "Lucía", action), action, World["Lucía"], Ct));
    }

    [Fact]
    public async Task An_unknown_Node_is_denied_as_not_found()
    {
        var service = await CreateAsync(World);

        var denied = Assert.IsType<AuthorizationDecision.Denied>(await service.AuthorizeAsync(Pwa("lucia"), NodeActions.Read, World.UnknownNode, Ct));

        Assert.Equal(DenialReason.NodeNotFound, denied.Reason);
    }
}

/// <summary>The reduced suite over the real service (in memory): a guarantee that it is a subset of the full one.</summary>
public sealed class AuthorizationServiceReducedContractTestsOverMemory : AuthorizationServiceReducedContractTests
{
    protected override Task<IAuthorizationService> CreateAsync(AuthorizationWorld world) =>
        Task.FromResult<IAuthorizationService>(new MemoryRig(world).Service);
}
