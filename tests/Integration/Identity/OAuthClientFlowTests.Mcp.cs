using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

public sealed partial class OAuthClientFlowTests
{
    private const string McpResource = "https://nube.example.org/mcp";
    private const string LanMcpResource = "http://192.168.1.10:8080/mcp";
    private const string McpScope = "dc.mcp offline_access";

    [Theory]
    [InlineData(McpResource, McpResource)]
    [InlineData(LanMcpResource, LanMcpResource)]
    [InlineData("HTTPS://Nube.Example.org:443/mcp", McpResource)]
    public async Task A_token_for_the_MCP_resource_has_it_as_audience(string requested, string audience)
    {
        await using var host = await StartAsync();
        var (_, browser, clientId) = await McpClientAsync(host);
        var (verifier, challenge) = Pkce();

        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, requested));
        var shown = await JsonAsync(await browser.GetAsync($"/api/auth/consent/{requestId}"));
        Assert.Equal(audience, shown.GetProperty("resource").GetString());
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), requested)));

        var (audiences, kind) = await DecodeAsync(host, tokens.Access);
        Assert.Equal([audience], audiences);
        Assert.Equal("oauth_client", kind);

        var kept = await TokensAsync(await RefreshAsync(host, clientId, tokens.Refresh));
        Assert.Equal([audience], (await DecodeAsync(host, kept.Access)).Audiences);
        var again = await TokensAsync(await TokenAsync(host, With(RefreshGrant(clientId, kept.Refresh), requested)));
        Assert.Equal([audience], (await DecodeAsync(host, again.Access)).Audiences);
    }

    [Theory]
    [InlineData(McpScope, null)]
    [InlineData(McpScope, "https://otra.example/mcp")]
    [InlineData(McpScope, "https://nube.example.org/mcp/")]
    [InlineData(McpScope, "https://nube.example.org/mcp?x=1")]
    [InlineData(McpScope, "https://nube.example.org/")]
    [InlineData(McpScope, McpResource + "|https://otra.example/mcp")]
    [InlineData(McpScope, McpResource + "|" + LanMcpResource)]
    [InlineData("openid", McpResource)]
    public async Task An_authorization_with_the_wrong_resource_is_an_invalid_target(string scope, string? resources)
    {
        await using var host = await StartAsync();
        var (_, browser, clientId) = await McpClientAsync(host, "openid");

        var response = await browser.GetAsync(McpAuthorizeUrl(clientId, scope, Pkce().Challenge, resources?.Split('|') ?? []));

        Assert.StartsWith(LoopbackRequest, response.Headers.Location?.OriginalString);
        Assert.Equal("invalid_target", Query(response.Headers.Location!, "error"));
    }

    [Fact]
    public async Task The_scope_dc_mcp_is_only_for_third_parties_and_never_together_with_dc_api()
    {
        await using var host = await StartAsync();
        var (admin, browser, clientId) = await McpClientAsync(host);
        var body = new { displayName = "Mixto", redirectUris = new[] { Loopback }, allowedScopes = new[] { "dc.api", "dc.mcp" } };

        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients", body, admin), HttpStatusCode.BadRequest, "invalid_scope");
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Patch, $"/api/admin/oauth-clients/{clientId}",
            new { allowedScopes = body.allowedScopes }, admin), HttpStatusCode.BadRequest, "invalid_scope");

        var both = await browser.GetAsync(McpAuthorizeUrl(clientId, "dc.mcp dc.api", Pkce().Challenge, McpResource));
        await AssertInvalidScopeAsync(both);
        const string pwa = "https://nube.example.org/auth/callback";
        var firstParty = await browser.GetAsync(
            $"/connect/authorize?response_type=code&client_id=devicecloud-pwa&redirect_uri={Uri.EscapeDataString(pwa)}&scope=dc.mcp&state=st" +
            $"&code_challenge={Pkce().Challenge}&code_challenge_method=S256&resource={Uri.EscapeDataString(McpResource)}");
        await AssertInvalidScopeAsync(firstParty);
    }

    /// <summary>The error goes back to the client when its redirect_uri is already trusted, and stays here when not.</summary>
    private static async Task AssertInvalidScopeAsync(HttpResponseMessage response)
    {
        if (response.Headers.Location is { } location)
            Assert.Equal("invalid_scope", Query(location, "error"));
        else
            Assert.Contains("error:invalid_scope", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(LanMcpResource)]
    [InlineData("https://otra.example/mcp")]
    public async Task The_code_is_exchanged_only_for_the_resource_it_was_authorized_for(string? resource)
    {
        await using var host = await StartAsync();
        var (_, browser, clientId) = await McpClientAsync(host);
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        var grant = CodeGrant(clientId, LoopbackRequest, code, verifier);

        var response = await TokenAsync(host, resource is null ? grant : With(grant, resource));

        await AssertInvalidTargetAsync(response);
    }

    [Theory]
    [InlineData(McpScope, McpResource, LanMcpResource)]
    [InlineData(McpScope, McpResource, "https://otra.example/mcp")]
    [InlineData("openid offline_access", null, McpResource)]
    public async Task A_refresh_for_another_resource_is_refused_without_consuming_the_token(string scope, string? authorized, string asked)
    {
        await using var host = await StartAsync();
        var (_, browser, clientId) = await McpClientAsync(host, "openid");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, scope, challenge, authorized is null ? [] : [authorized]));
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        var grant = CodeGrant(clientId, LoopbackRequest, code, verifier);
        var tokens = await TokensAsync(await TokenAsync(host, authorized is null ? grant : With(grant, authorized)));

        await AssertInvalidTargetAsync(await TokenAsync(host, With(RefreshGrant(clientId, tokens.Refresh), asked)));

        var next = await TokensAsync(await RefreshAsync(host, clientId, tokens.Refresh));
        Assert.NotEqual(tokens.Refresh, next.Refresh);
    }

    [Fact]
    public async Task The_metadata_announces_dc_mcp_and_public_clients()
    {
        await using var host = await StartAsync();
        using var client = host.SecureClient();

        var metadata = await JsonAsync(await client.GetAsync("/.well-known/openid-configuration"));
        string?[] List(string name) => [.. metadata.GetProperty(name).EnumerateArray().Select(v => v.GetString())];

        Assert.Contains("dc.mcp", List("scopes_supported"));
        Assert.Contains("none", List("token_endpoint_auth_methods_supported"));
        Assert.DoesNotContain("private_key_jwt", List("token_endpoint_auth_methods_supported"));
    }

    /// <summary>Anonymous by design: a bearer changes nothing there (see AnonymousAccessTests) or it is the authorization server itself.</summary>
    private static readonly string[] IgnoreTheBearer =
    [
        "POST /api/auth/login", "POST /api/invitations/inspect", "POST /api/invitations/accept", "GET /api/setup/status", "POST /api/setup",
        "GET /api/content/{ticket}", "HEAD /api/content/{ticket}",
    ];

    // The routes come from the Host, so a new one is swept without touching this test.
    [Fact]
    public async Task An_MCP_access_token_is_refused_by_every_REST_route_without_ending_its_Session()
    {
        await using var host = await StartAsync();
        var (_, browser, clientId) = await McpClientAsync(host, "openid", "profile");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, "openid " + McpScope, challenge, McpResource));
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), McpResource)));

        var routes = host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Pattern: Normalize(e.RoutePattern.RawText!))))
            .Where(r => r.Pattern.StartsWith("/api", StringComparison.Ordinal) || r.Pattern == "/connect/userinfo")
            .Distinct().OrderBy(r => r.Pattern).ThenBy(r => r.Method).ToList();
        Assert.True(routes.Count > 50, $"only {routes.Count} routes found: the sweep is not seeing the Host");
        using var client = host.SecureClient();
        var accepted = new List<string>();

        foreach (var (method, pattern) in routes.Where(r => !IgnoreTheBearer.Contains($"{r.Method} {r.Pattern}")))
        {
            var path = Regex.Replace(pattern, @"\{\*?(\w+)\}", m => m.Groups[1].Value.Contains("id", StringComparison.OrdinalIgnoreCase) ? Guid.NewGuid().ToString() : "x");
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
            if (pattern == "/connect/userinfo" && method == "POST")
                request.Content = new FormUrlEncodedContent([]);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                accepted.Add($"{method} {pattern} -> {(int)response.StatusCode}");
        }

        Assert.True(accepted.Count == 0, "Routes that did not refuse the MCP access token:\n" + string.Join("\n", accepted));
        await TokensAsync(await RefreshAsync(host, clientId, tokens.Refresh));
    }

    private static string Normalize(string pattern) => Regex.Replace(pattern, @"\{(\*?\w+)(:[^}]+)?\}", "{$1}");

    private static async Task<(string Admin, HttpClient Browser, string ClientId)> McpClientAsync(OidcTestHost host, params string[] more)
    {
        var (admin, _) = await SuperadminAsync(host);
        var clientId = await RegisterAsync(host, admin, "Claude", [Loopback], ["dc.mcp", "offline_access", .. more]);
        return (admin, await SignedInAsync(host, "diego"), clientId);
    }

    private static string McpAuthorizeUrl(string clientId, string scope, string challenge, params string[] resources) =>
        AuthorizeUrl(clientId, LoopbackRequest, scope, challenge) + string.Concat(resources.Select(r => $"&resource={Uri.EscapeDataString(r)}"));

    private static Dictionary<string, string> With(Dictionary<string, string> form, string resource) => new(form) { ["resource"] = resource };

    private static Dictionary<string, string> RefreshGrant(string clientId, string refresh) =>
        new() { ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["refresh_token"] = refresh };

    private static async Task<(string Access, string Refresh)> TokensAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("access_token").GetString()!, body.GetProperty("refresh_token").GetString()!);
    }

    private static async Task AssertInvalidTargetAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_target", (await JsonAsync(response)).GetProperty("error").GetString());
    }

    /// <summary>Opens the access token with the server's own keys, as a resource server that trusts it would.</summary>
    private static async Task<(string[] Audiences, string? Kind)> DecodeAsync(OidcTestHost host, string access)
    {
        var options = host.Factory.Services.GetRequiredService<IOptionsMonitor<OpenIddictServerOptions>>().CurrentValue;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(access, new TokenValidationParameters
        {
            ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false, ValidTypes = ["at+jwt"],
            IssuerSigningKeys = options.SigningCredentials.Select(c => c.Key),
            TokenDecryptionKeys = options.EncryptionCredentials.Select(c => c.Key),
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        var token = (JsonWebToken)result.SecurityToken;
        token = token.InnerToken ?? token;
        return ([.. token.Audiences], token.TryGetPayloadValue<string>("dc_kind", out var kind) ? kind : null);
    }
}
