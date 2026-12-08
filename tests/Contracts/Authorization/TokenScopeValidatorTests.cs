using DeviceCloud.Authorization.Application;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Contracts;
using NodeActions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Contract.Tests.Authorization;

/// <summary>Issue 0088: <c>ITokenScopeValidator</c> over the real <c>AuthorizationService</c> and in-memory ports (authorization.md 7.8).</summary>
public sealed class TokenScopeValidatorTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly AuthorizationWorld _world = AuthorizationWorld.Standard();

    private CurrentPrincipal Pwa(string user)
    {
        var id = _world.Named(user);
        return new CurrentPrincipal(PrincipalType.User, id, id, _world.Roles[id], null, Guid.NewGuid(), SessionKind.Pwa);
    }

    private Task<TokenScopeValidation> Validate(string user, params Guid[] nodes)
    {
        var rig = new MemoryRig(_world);
        return new TokenScopeValidator(rig.Storage, rig.Service).ValidateAsync(Pwa(user), nodes, Ct);
    }

    [Fact]
    public async Task The_owner_validates_a_Token_over_her_folder()
    {
        Assert.IsType<TokenScopeValidation.Valid>(await Validate("lucia", _world["Lucía/Fotos"]));
    }

    [Fact]
    public async Task A_user_with_token_issue_validates_and_a_user_with_only_read_is_denied_with_the_Node_id()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), NodeActions.Read);
        Assert.Equal(new TokenScopeValidation.Denied(_world["Lucía/Fotos"]), await Validate("pablo", _world["Lucía/Fotos"]));

        _world.Grant("Lucía/Docs", AcePrincipal.User(_world.Named("pablo")), NodeActions.Read | NodeActions.TokenIssue);
        Assert.IsType<TokenScopeValidation.Valid>(await Validate("pablo", _world["Lucía/Docs"]));
    }

    [Fact]
    public async Task An_unknown_or_trashed_Node_is_InvalidScope_with_its_id()
    {
        _world.TrashedNodes.Add(_world["Lucía/Docs"]);

        Assert.Equal(new TokenScopeValidation.InvalidScope(_world.UnknownNode), await Validate("lucia", _world.UnknownNode));
        Assert.Equal(new TokenScopeValidation.InvalidScope(_world["Lucía/Docs"]), await Validate("lucia", _world["Lucía/Docs"]));
    }

    [Fact]
    public async Task The_first_offending_Node_is_reported_and_all_valid_Nodes_pass()
    {
        _world.Grant("Lucía/Fotos", AcePrincipal.User(_world.Named("pablo")), NodeActions.TokenIssue);

        Assert.Equal(new TokenScopeValidation.Denied(_world["Lucía/Docs"]), await Validate("pablo", _world["Lucía/Fotos"], _world["Lucía/Docs"]));
        Assert.IsType<TokenScopeValidation.Valid>(await Validate("pablo", _world["Lucía/Fotos"]));
    }
}
