using IdentityErrorCodes = DeviceCloud.Identity.Contracts.IdentityErrorCodes;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Domain.Errors;
using Xunit;

namespace DeviceCloud.Unit.Tests.Identity;

public class TokenTests
{
    private static readonly TimeSpan Max = TimeSpan.FromDays(365);
    private static readonly Guid Node = Guid.CreateVersion7();

    private static TokenScope Scope(params string[] actions) => TokenScope.Create([Node], actions);

    private static Token Issue(DateTimeOffset? expiresAt, TokenScope? scope = null, string name = "backup key") =>
        Token.Issue(TokenId.New(), UserId.New(), TokenKind.ApiKey, name, TokenPrefix.Create("AbCdEfGh1234"),
            Fixtures.Hash("secret"), scope ?? Scope("read"), Fixtures.Now, expiresAt, Max);

    private static string Code(Action act) => Assert.Throws<IdentityDomainException>(act).Code;

    // Escenario: Token con acción prohibida
    [Theory]
    [InlineData("share")]
    [InlineData("admin")]
    [InlineData("token.issue")]
    public void Sensitive_actions_are_forbidden(string action) =>
        Assert.Equal(IdentityErrorCodes.ForbiddenScopeAction, Code(() => Scope("read", action)));

    // Escenario: Token sin caducidad o con caducidad excesiva
    [Fact]
    public void Missing_expiration_is_rejected() =>
        Assert.Equal(IdentityErrorCodes.ExpirationRequired, Code(() => Issue(null)));

    [Fact]
    public void Expiration_beyond_the_maximum_is_rejected() =>
        Assert.Equal(IdentityErrorCodes.ExpirationTooLong, Code(() => Issue(Fixtures.Now.AddDays(400))));

    [Fact]
    public void Expiration_exactly_at_the_maximum_is_accepted_and_one_tick_more_is_not()
    {
        Assert.Equal(Fixtures.Now + Max, Issue(Fixtures.Now + Max).ExpiresAt);
        Assert.Equal(IdentityErrorCodes.ExpirationTooLong, Code(() => Issue(Fixtures.Now + Max + TimeSpan.FromTicks(1))));
    }

    [Fact]
    public void An_expiration_in_the_past_counts_as_missing() =>
        Assert.Equal(IdentityErrorCodes.ExpirationRequired, Code(() => Issue(Fixtures.Now)));

    [Fact]
    public void Empty_or_unknown_actions_are_an_invalid_scope()
    {
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => Scope()));
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => Scope("read", "execute")));
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => Scope("READ")));
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => TokenScope.Create([Guid.Empty], ["read"])));
    }

    [Fact]
    public void Every_non_sensitive_catalog_action_is_accepted_and_duplicates_collapse()
    {
        var actions = ScopeAction.Catalog.Where(a => !a.IsSensitive).Select(a => a.Value).ToArray();
        Assert.Equal(["read", "write", "delete", "restore", "move", "history", "backup.manage"], actions);

        var scope = TokenScope.Create([Node, Node], [.. actions, "read"]);
        Assert.Equal(actions.Length, scope.ScopeActions.Count);
        Assert.Single(scope.ScopeNodeIds);
    }

    [Fact]
    public void The_sensitive_actions_are_exactly_share_admin_and_token_issue() =>
        Assert.Equal(["share", "admin", "token.issue"],
            ScopeAction.Catalog.Where(a => a.IsSensitive).Select(a => a.Value));

    [Fact]
    public void A_valid_token_is_usable_until_it_expires_or_is_revoked()
    {
        var token = Issue(Fixtures.Now.AddDays(30));
        Assert.True(token.IsUsable(Fixtures.Now.AddDays(29)));
        Assert.False(token.IsUsable(Fixtures.Now.AddDays(30)));

        var owner = UserId.New();
        token.Revoke(owner, Fixtures.Now.AddDays(1));
        Assert.False(token.IsUsable(Fixtures.Now.AddDays(2)));
        Assert.Equal(owner, token.RevokedByUserId);
        Assert.Equal(IdentityErrorCodes.TokenAlreadyRevoked, Code(() => token.Revoke(owner, Fixtures.Now.AddDays(3))));
    }

    [Fact]
    public void Blank_names_are_rejected() =>
        Assert.Equal(IdentityErrorCodes.InvalidTokenName, Code(() => Issue(Fixtures.Now.AddDays(1), name: " ")));

    [Fact]
    public void Prefix_has_twelve_alphanumeric_characters()
    {
        Assert.Throws<ArgumentException>(() => TokenPrefix.Create("short"));
        Assert.Throws<ArgumentException>(() => TokenPrefix.Create("abcdefgh_123"));
        Assert.Equal("abcdefgh1234", TokenPrefix.Create("abcdefgh1234").Value);
    }

    [Fact]
    public void Secret_hashes_compare_by_value_and_never_print_their_content()
    {
        Assert.Equal(Fixtures.Hash("a"), Fixtures.Hash("a"));
        Assert.NotEqual(Fixtures.Hash("a"), Fixtures.Hash("b"));
        Assert.DoesNotContain(Convert.ToHexString(Fixtures.Hash("a").Bytes), Fixtures.Hash("a").ToString());
        Assert.Throws<ArgumentException>(() => SecretHash.FromBytes(new byte[8]));
    }

    [Fact]
    public void Last_used_is_refreshed_at_most_once_a_minute()
    {
        var token = Issue(Fixtures.Now.AddDays(1));
        Assert.True(token.TouchLastUsed(Fixtures.Now));
        Assert.False(token.TouchLastUsed(Fixtures.Now.AddSeconds(30)));
        Assert.True(token.TouchLastUsed(Fixtures.Now.AddMinutes(1)));
    }
}

public class OAuthClientTests
{
    private static OAuthClient Register(IEnumerable<string> uris, IEnumerable<string>? scopes = null,
        OAuthClientKind kind = OAuthClientKind.ThirdParty, bool consent = false) =>
        OAuthClient.Register("client-1", "Claude Desktop", kind, uris, scopes ?? ["openid", "dc.api"], consent,
            Fixtures.Now, UserId.New());

    private static string Code(Action act) => Assert.Throws<IdentityDomainException>(act).Code;

    [Theory]
    [InlineData("https://app.example.com/callback")]
    [InlineData("http://127.0.0.1:53211/callback")]
    [InlineData("http://localhost:8080/cb")]
    public void Valid_redirect_uris(string uri) => Assert.Single(Register([uri]).RedirectUris);

    [Theory]
    [InlineData("http://example.com/callback")]
    [InlineData("ftp://example.com/callback")]
    [InlineData("com.example.app:/callback")]
    [InlineData("/relative/callback")]
    [InlineData("https://example.com/cb#fragment")]
    [InlineData("https://user:pw@example.com/cb")]
    [InlineData("")]
    public void Invalid_redirect_uris(string uri) =>
        Assert.Equal(IdentityErrorCodes.InvalidRedirectUri, Code(() => Register([uri])));

    [Fact]
    public void At_least_one_redirect_uri_is_required() =>
        Assert.Equal(IdentityErrorCodes.InvalidRedirectUri, Code(() => Register([])));

    [Fact]
    public void Scopes_must_be_known_and_not_empty()
    {
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => Register(["https://a.example/cb"], ["admin"])));
        Assert.Equal(IdentityErrorCodes.InvalidScope, Code(() => Register(["https://a.example/cb"], [])));
        Assert.Equal(["openid", "profile", "offline_access", "dc.api", "dc.mcp"], OAuthClient.KnownScopes);
    }

    [Fact]
    public void Third_party_clients_always_require_consent()
    {
        Assert.True(Register(["https://a.example/cb"], consent: false).RequireConsent);
        Assert.False(Register(["https://a.example/cb"], kind: OAuthClientKind.FirstPartyPwa).RequireConsent);
    }

    [Fact]
    public void Redirect_uri_matching_is_exact()
    {
        var client = Register(["https://a.example/cb"]);
        Assert.True(client.AllowsRedirectUri("https://a.example/cb"));
        Assert.False(client.AllowsRedirectUri("https://a.example/cb/"));
        Assert.False(client.AllowsRedirectUri("https://a.example/cb?x=1"));
        Assert.False(client.AllowsRedirectUri("https://A.example/cb2"));
        Assert.False(client.AllowsRedirectUri(null));
    }

    [Fact]
    public void Disabling_records_the_first_time_only()
    {
        var disabled = Register(["https://a.example/cb"]).Disable(Fixtures.Now);
        Assert.True(disabled.IsDisabled);
        Assert.Equal(Fixtures.Now, disabled.Disable(Fixtures.Now.AddDays(1)).DisabledAt);
    }
}
