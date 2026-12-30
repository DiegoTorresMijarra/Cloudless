using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0265: who may enter /mcp, with the real Host, PostgreSQL and OpenIddict.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string Challenge =
        "Bearer realm=\"mcp\", scope=\"dc.mcp\", resource_metadata=\"https://nube.example.org/.well-known/oauth-protected-resource/mcp\"";
    private const string Refused = Challenge + ", error=\"invalid_token\"";
    private const string MetadataPath = "/.well-known/oauth-protected-resource/mcp";

    [McpServerToolType]
    public sealed class WhoTools(ICurrentPrincipalAccessor principal)
    {
        [McpServerTool(Name = "probe_who")]
        public string Who() => JsonSerializer.Serialize(principal.Current is not { } p ? null : new
        {
            type = p.Type.ToString(),
            session = p.SessionKind?.ToString(),
            actions = p.Scope?.ScopeActions,
        });
    }

    private Task<OidcTestHost> StartMcpAsync(TimeProvider? clock = null) => StartAsync(clock: clock, configure: s => s.AddMcpServer().WithTools<WhoTools>());

    private static async Task<(string Admin, UserId Diego, string ClientId, string Access)> McpTokenAsync(OidcTestHost host)
    {
        var (admin, browser, clientId) = await McpClientAsync(host);
        using (browser)
        {
            var (verifier, challenge) = Pkce();
            var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
            var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
            var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), McpResource)));
            var diego = await WithAsync<IUserRepository, UserId>(host,
                async users => (await users.FindByUserNameAsync(UserName.Create("diego").Normalized, CancellationToken.None))!.Id);
            return (admin, diego, clientId, tokens.Access);
        }
    }

    private static async Task<HttpResponseMessage> McpAsync(OidcTestHost host, string[] authorization, string url = "https://localhost/mcp",
        HttpContent? content = null, string? cookie = null)
    {
        var client = host.ClientAt(new Uri(url).GetLeftPart(UriPartial.Authority));
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = content ?? new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        if (authorization.Length > 0) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return await client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> McpAsync(OidcTestHost host, string bearer) => McpAsync(host, [$"Bearer {bearer}"]);

    private static async Task<JsonElement> WhoAsync(OidcTestHost host, string bearer)
    {
        var http = host.SecureClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("https://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" },
        }, http);
        await using var client = await McpClient.CreateAsync(transport);
        var result = await client.CallToolAsync("probe_who", new Dictionary<string, object?>());
        return JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement.Clone();
    }

    private static void AssertChallenge(HttpResponseMessage response, string expected)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(expected, Assert.Single(response.Headers.GetValues("WWW-Authenticate")));
    }

    private static async Task<List<string>> McpRefusalsAsync(OidcTestHost host) =>
        [.. (await DetailsAsync(host, "mcp.access.denied")).Select(e => JsonDocument.Parse(e.Details).RootElement.GetProperty("data").GetProperty("reason").GetString()!).Order()];

    // Escenario: un Token de IA entra
    [Fact]
    public async Task An_ai_token_enters_mcp_as_a_Token_with_its_scope()
    {
        await using var host = await StartMcpAsync();
        var (_, diego) = await SuperadminAsync(host);
        var secret = await AiTokenAsync(host, diego);

        Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, secret)).StatusCode);
        var who = await WhoAsync(host, secret);
        Assert.Equal(("Token", "read"), (who.GetProperty("type").GetString(), who.GetProperty("actions")[0].GetString()));
    }

    // Escenario: un Token de cliente OAuth con la audiencia MCP entra
    [Fact]
    public async Task An_OAuth_token_for_the_MCP_resource_enters_as_oauth_client_with_the_scope_of_the_grant()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);

        Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, mcp.Access)).StatusCode);
        var who = await WhoAsync(host, mcp.Access);
        Assert.Equal(("OAuthClient", "read"), (who.GetProperty("session").GetString(), who.GetProperty("actions")[0].GetString()));
        // The mirror of 0261: it opens nothing else.
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(host, mcp.Access));
    }

    // Escenario: sin credencial, el 401 ensena donde autorizarse
    [Fact]
    public async Task Without_a_credential_the_401_says_where_to_authorize_and_is_not_audited()
    {
        await using var host = await StartMcpAsync();

        AssertChallenge(await McpAsync(host, []), Challenge);
        AssertChallenge(await McpAsync(host, [], "http://192.168.1.10:8080/mcp"),
            "Bearer realm=\"mcp\", scope=\"dc.mcp\", resource_metadata=\"http://192.168.1.10:8080/.well-known/oauth-protected-resource/mcp\"");
        AssertChallenge(await McpAsync(host, [], "https://evil.example.com/mcp"), Challenge);
        Assert.Empty(await McpRefusalsAsync(host));
    }

    // Escenarios: clave de API, sesion de la PWA y dc.api (mcp.md 3.1), y cada credencial ajena
    [Fact]
    public async Task Every_other_credential_gets_401_on_mcp_with_its_audited_reason()
    {
        await using var host = await StartMcpAsync();
        var g = await GrantedAsync(host); // a dc.api client of diego, superadmin
        var apiKey = await SeedTokenAsync(host, g.Diego, TokenKind.ApiKey);
        var device = await host.MintAsync("device", g.Diego.Value);
        var revokedAi = await AiTokenAsync(host, g.Diego, revoked: true);

        AssertChallenge(await McpAsync(host, apiKey), Refused);
        AssertChallenge(await McpAsync(host, g.Admin), Refused);
        AssertChallenge(await McpAsync(host, g.Access), Refused);
        AssertChallenge(await McpAsync(host, device), Refused);
        AssertChallenge(await McpAsync(host, revokedAi), Refused);
        AssertChallenge(await McpAsync(host, "no-es-un-token"), Refused);

        Assert.Equal(["invalid_token", "token_kind_not_allowed", "wrong_audience"], (await McpRefusalsAsync(host)).Distinct());
        var entries = await DetailsAsync(host, "mcp.access.denied");
        Assert.DoesNotContain(entries, e => e.Details.Contains(apiKey) || e.Details.Contains(g.Access));
        // Nothing was revoked by presenting a token at the wrong door, and the API key was not marked as used.
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(host, g.Access));
        Assert.Null(await LastUsedAsync(host, apiKey));
        Assert.Empty(await DetailsAsync(host, "identity.access.denied"));
    }

    // Escenario: concesion revocada
    [Fact]
    public async Task A_revoked_grant_answers_401_no_grant_and_an_inactive_user_user_inactive()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);
        var ai = await AiTokenAsync(host, mcp.Diego);
        Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, mcp.Access)).StatusCode);

        Assert.True(await MarkRevokedAsync(host, (await GrantAsync(host, mcp.Diego, mcp.ClientId))!));
        AssertChallenge(await McpAsync(host, mcp.Access), Refused);
        Assert.Equal(["no_grant"], await McpRefusalsAsync(host));

        await ExecuteSqlAsync(host, "update identity.users set \"Status\" = 'Deactivated'");
        AssertChallenge(await McpAsync(host, ai), Refused);
        Assert.Contains("user_inactive", await McpRefusalsAsync(host));
    }

    [Fact]
    public async Task The_credential_is_only_read_from_one_well_formed_Authorization_header()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);
        var ai = await AiTokenAsync(host, mcp.Diego);

        foreach (var token in new[] { mcp.Access, ai })
        {
            AssertChallenge(await McpAsync(host, [], $"https://localhost/mcp?access_token={token}"), Challenge);
            // A form body never reaches a handler: the endpoint of the SDK only takes JSON, so routing answers 415.
            Assert.Equal(HttpStatusCode.UnsupportedMediaType,
                (await McpAsync(host, [], content: new FormUrlEncodedContent(new Dictionary<string, string> { ["access_token"] = token }))).StatusCode);
            AssertChallenge(await McpAsync(host, [], cookie: $"access_token={token}"), Challenge);
            AssertChallenge(await McpAsync(host, [$"Bearer {token}", $"Bearer {token}"]), Refused);
            AssertChallenge(await McpAsync(host, [$"Basic {token}"]), Refused);
            AssertChallenge(await McpAsync(host, [$"Bearer {token} x"]), Refused);
        }
        AssertChallenge(await McpAsync(host, ["Bearer"]), Refused);
    }

    // Escenarios: metadatos, sin alias en la raiz y el interruptor
    [Fact]
    public async Task The_protected_resource_metadata_names_the_resource_of_the_public_url_and_the_issuer()
    {
        await using var host = await StartMcpAsync();
        using var client = host.SecureClient();
        var issuer = (await JsonAsync(await client.GetAsync("/.well-known/openid-configuration"))).GetProperty("issuer").GetString();
        Assert.Equal("https://nube.example.org/", issuer);

        foreach (var (origin, resource) in new[]
                 {
                     ("https://nube.example.org", McpResource), ("http://192.168.1.10:8080", LanMcpResource),
                     ("https://evil.example.com", McpResource),
                 })
        {
            using var at = host.ClientAt(origin);
            var response = await at.GetAsync(MetadataPath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var document = await JsonAsync(response);
            Assert.Equal(resource, document.GetProperty("resource").GetString());
            Assert.Equal([issuer], Strings(document, "authorization_servers"));
            Assert.Equal(["dc.mcp", "offline_access"], Strings(document, "scopes_supported"));
            Assert.Equal(["header"], Strings(document, "bearer_methods_supported"));
            Assert.Equal("Device Cloud", document.GetProperty("resource_name").GetString());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/.well-known/oauth-protected-resource")).StatusCode);
    }

    [Fact]
    public async Task With_the_switch_off_the_metadata_and_mcp_answer_404()
    {
        await using var host = await StartMcpAsync();
        var (admin, _) = await SuperadminAsync(host);
        using var client = host.SecureClient();
        var edit = new HttpRequestMessage(HttpMethod.Put, "/api/admin/settings/Mcp:Enabled") { Content = JsonContent.Create(new { value = false }) };
        edit.Headers.Authorization = new("Bearer", admin);
        edit.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(edit)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(MetadataPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAsync(host, [])).StatusCode);
    }

    [Fact]
    public async Task Every_route_of_the_SDK_under_mcp_is_marked_and_protected()
    {
        await using var host = await StartMcpAsync();

        var routes = host.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("mcp", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(routes);
        Assert.All(routes, r => Assert.NotNull(r.Metadata.GetMetadata<McpResourceEndpoint>()));
        Assert.Equal(["POST"], routes.SelectMany(r => r.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods).Distinct());
    }

    // Contrato: el cliente del SDK descubre el servidor de autorizacion desde el 401 y completa PKCE
    [Fact]
    public async Task The_SDK_client_discovers_the_authorization_server_from_the_401_and_lists_the_tools()
    {
        await using var host = await StartMcpAsync();
        var (_, browser, clientId) = await McpClientAsync(host);
        using var _ = browser;
        var http = host.ClientAt("https://nube.example.org");
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(McpResource),
            TransportMode = HttpTransportMode.StreamableHttp,
            OAuth = new ClientOAuthOptions
            {
                ClientId = clientId,
                RedirectUri = new Uri(LoopbackRequest),
                AuthorizationCallbackHandler = async (context, _) =>
                {
                    var requestId = await ConsentRequiredAsync(browser, context.AuthorizationUri.PathAndQuery);
                    var callback = await ApproveAsync(browser, requestId, approve: true);
                    return new AuthorizationResult { Code = Query(callback, "code"), State = Query(callback, "state"), Iss = Query(callback, "iss") };
                },
            },
        }, http);

        await using var client = await McpClient.CreateAsync(transport);

        Assert.Contains(await client.ListToolsAsync(), t => t.Name == "list_roots");
    }

    private static async Task<string> SeedTokenAsync(OidcTestHost host, UserId owner, TokenKind kind, bool revoked = false)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(kind);
        var now = DateTimeOffset.UtcNow;
        var token = Token.Issue(TokenId.New(), owner, kind, "fixture", generated.Prefix, generated.Hash, DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]),
            now, now.AddDays(30), TimeSpan.FromDays(365));
        var store = scope.ServiceProvider.GetRequiredService<ITokenStore>();
        await store.AddAsync(token, CancellationToken.None);
        if (revoked) await ExecuteSqlAsync(host, $"update identity.tokens set \"RevokedAt\" = now() where \"Id\" = '{token.Id.Value}'");
        return generated.Secret;
    }

    private static Task<string> AiTokenAsync(OidcTestHost host, UserId owner, bool revoked = false) =>
        SeedTokenAsync(host, owner, TokenKind.Ai, revoked);

    private static async Task<DateTimeOffset?> LastUsedAsync(OidcTestHost host, string secret)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return (await context.Database.SqlQueryRaw<DateTimeOffset?>("select \"LastUsedAt\" as \"Value\" from identity.tokens").ToListAsync()).FirstOrDefault(d => d is not null);
    }

    private static async Task ExecuteSqlAsync(OidcTestHost host, string sql)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.ExecuteSqlRawAsync(sql);
    }
}
