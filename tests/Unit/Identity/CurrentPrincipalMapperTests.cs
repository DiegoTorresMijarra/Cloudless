using System.Security.Claims;
using DeviceCloud.Api.Security;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

/// <summary>Issue 0022: the claims of an access token become a <see cref="CurrentPrincipal"/> (identity.md 3.4 and 6.1).</summary>
public class CurrentPrincipalMapperTests
{
    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), authenticationType: "test"));

    private static readonly Guid UserId = Guid.NewGuid();

    [Theory]
    [InlineData("pwa", SessionKind.Pwa)]
    [InlineData("oauth_client", SessionKind.OAuthClient)]
    public void A_user_session_maps_to_its_kind(string dcKind, SessionKind expected)
    {
        var session = Guid.NewGuid();

        var principal = CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", dcKind), ("dc_session", session.ToString()), ("dc_role", "admin")));

        Assert.NotNull(principal);
        Assert.Equal(PrincipalType.User, principal.Type);
        Assert.Equal(expected, principal.SessionKind);
        Assert.Equal(UserId, principal.PrincipalId);
        Assert.Equal(UserId, principal.UserId);
        Assert.Equal(session, principal.SessionId);
        Assert.Equal(GlobalRole.Admin, principal.Role);
        // A third-party client always carries a scope, empty without the claims of a grant; a first-party session has none (issue 0259).
        if (expected == SessionKind.OAuthClient)
        {
            Assert.NotNull(principal.Scope);
            Assert.Empty(principal.Scope.ScopeNodeIds);
            Assert.Empty(principal.Scope.ScopeActions);
        }
        else
        {
            Assert.Null(principal.Scope);
        }
    }

    [Fact]
    public void A_device_session_has_the_device_as_principal_and_the_owner_as_user()
    {
        var device = Guid.NewGuid();

        var principal = CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", "device"), ("dc_device", device.ToString())));

        Assert.NotNull(principal);
        Assert.Equal(PrincipalType.Device, principal.Type);
        Assert.Equal(device, principal.PrincipalId);
        Assert.Equal(UserId, principal.UserId);
        Assert.Equal(SessionKind.Device, principal.SessionKind);
    }

    [Fact]
    public void A_token_maps_to_the_Token_principal_with_its_scope_and_no_session()
    {
        var token = Guid.NewGuid();
        var node = Guid.NewGuid();

        var principal = CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", "token"), ("dc_token", token.ToString()),
            ("dc_role", "superadmin"), ("dc_scope_node", node.ToString()), ("dc_scope_action", "read"), ("dc_scope_action", "history")));

        Assert.NotNull(principal);
        Assert.Equal(PrincipalType.Token, principal.Type);
        Assert.Equal(token, principal.PrincipalId);
        Assert.Equal(UserId, principal.UserId);
        Assert.Equal(GlobalRole.Superadmin, principal.Role);
        Assert.Null(principal.SessionId);
        Assert.Null(principal.SessionKind);
        Assert.Equal([node], principal.Scope!.ScopeNodeIds);
        Assert.Equal(["read", "history"], principal.Scope.ScopeActions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    public void A_token_claim_set_without_a_valid_token_id_is_refused(string? tokenId)
    {
        var claims = new List<(string, string)> { ("sub", UserId.ToString()), ("dc_kind", "token"), ("dc_scope_action", "read") };
        if (tokenId is not null) claims.Add(("dc_token", tokenId));

        Assert.Null(CurrentPrincipalMapper.TryMap(User(claims.ToArray())));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hacker")]
    [InlineData("PWA")]
    public void An_unknown_or_missing_dc_kind_is_refused(string? dcKind)
    {
        var claims = new List<(string, string)> { ("sub", UserId.ToString()) };
        if (dcKind is not null) claims.Add(("dc_kind", dcKind));

        Assert.Null(CurrentPrincipalMapper.TryMap(User(claims.ToArray())));
    }

    [Fact]
    public void A_device_token_without_dc_device_is_refused() =>
        Assert.Null(CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", "device"))));

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    public void A_subject_that_is_not_a_guid_is_refused(string sub) =>
        Assert.Null(CurrentPrincipalMapper.TryMap(User(("sub", sub), ("dc_kind", "pwa"))));

    [Fact]
    public void A_malformed_session_claim_is_refused() =>
        Assert.Null(CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", "pwa"), ("dc_session", "nope"))));

    [Fact]
    public void An_unknown_role_means_the_least_privilege()
    {
        var principal = CurrentPrincipalMapper.TryMap(User(("sub", UserId.ToString()), ("dc_kind", "pwa"), ("dc_role", "root")));

        Assert.Equal(GlobalRole.User, principal!.Role);
    }

    [Fact]
    public void An_anonymous_user_is_refused()
    {
        Assert.Null(CurrentPrincipalMapper.TryMap(null));
        Assert.Null(CurrentPrincipalMapper.TryMap(new ClaimsPrincipal(new ClaimsIdentity())));
    }
}
