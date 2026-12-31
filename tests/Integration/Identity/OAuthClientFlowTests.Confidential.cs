using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Confidential clients (issue 0308).</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string FailedAuthentication = "identity.oauth_client.authentication_failed";

    private sealed record Confidential(string ClientId, string Secret, string Admin, Guid AdminId);

    private static async Task<HttpResponseMessage> PostClientAsync(OidcTestHost host, string? bearer, string? clientType, string redirectUri = Https) =>
        await SendAsync(host, HttpMethod.Post, "/api/admin/oauth-clients",
            new { displayName = "Claude connector", redirectUris = new[] { redirectUri }, allowedScopes = new[] { "openid", "offline_access", "dc.mcp" }, clientType }, bearer);

    private static async Task<Confidential> RegisterConfidentialAsync(OidcTestHost host)
    {
        var (admin, adminId) = await SuperadminAsync(host);
        var response = await PostClientAsync(host, admin, "confidential");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? "");
        var body = await JsonAsync(response);
        await SeedConsentFoldersAsync(host);
        return new Confidential(body.GetProperty("clientId").GetString()!, body.GetProperty("clientSecret").GetString()!, admin, adminId.Value);
    }

    private static AuthenticationHeaderValue Basic(string clientId, string secret) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));

    /// <summary>Sends the form authenticating with <c>client_secret_basic</c> or <c>client_secret_post</c>; with no secret, not at all.</summary>
    private static async Task<HttpResponseMessage> AuthenticatedAsync(OidcTestHost host, string path, Dictionary<string, string> form,
        string clientId, string? secret, bool basic)
    {
        using var client = host.SecureClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        var body = new Dictionary<string, string>(form);
        if (secret is not null && basic)
        {
            request.Headers.Authorization = Basic(clientId, secret);
        }
        else if (secret is not null)
        {
            body["client_secret"] = secret;
        }

        request.Content = new FormUrlEncodedContent(body);
        return await client.SendAsync(request);
    }

    private static async Task<Dictionary<string, string>> AuthorizedCodeAsync(OidcTestHost host, Confidential c)
    {
        using var browser = await SignedInAsync(host, "diego");
        var (verifier, challenge) = Pkce();
        var requestId = await ConsentRequiredAsync(browser,
            AuthorizeUrl(c.ClientId, Https, McpScope, challenge) + "&resource=" + Uri.EscapeDataString(McpResource));
        var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
        return With(CodeGrant(c.ClientId, Https, code, verifier), McpResource);
    }

    private static async Task AssertOAuthErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal((status, error), (response.StatusCode, JsonDocument.Parse(body).RootElement.GetProperty("error").GetString()));
        Assert.DoesNotContain("access_token", body);
    }

    private static async Task<List<DeviceCloud.Audit.Domain.AuditEntry>> AuditEntriesAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
    }

    private static async Task AssertNowhereInDatabaseAsync(OidcTestHost host, params string[] values)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand("SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')", connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.NotEmpty(tables);
        foreach (var table in tables)
        {
            foreach (var value in values)
            {
                await using var search = new NpgsqlCommand($"SELECT count(*) FROM {table} t WHERE strpos(t::text, @value) > 0", connection);
                search.Parameters.AddWithValue("value", value);
                Assert.True((long)(await search.ExecuteScalarAsync())! == 0, $"Secret found in {table}");
            }
        }
    }

    // Escenarios: crear un cliente confidencial; canjear con secreto y PKCE; el secreto no queda en ninguna parte
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_confidential_client_completes_the_flow_and_its_secret_is_stored_nowhere(bool basic)
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await StartAsync(logs: logs);
        var c = await RegisterConfidentialAsync(host);
        Assert.StartsWith("dc_cs_", c.Secret);
        var listed = await (await SendAsync(host, HttpMethod.Get, "/api/admin/oauth-clients", null, c.Admin)).Content.ReadAsStringAsync();
        Assert.Contains("\"clientType\":\"confidential\"", listed);
        Assert.Contains("\"secretRotatedAt\":\"", listed);
        Assert.DoesNotContain(c.Secret, listed);
        var grant = await AuthorizedCodeAsync(host, c);

        var tokens = await TokensAsync(await AuthenticatedAsync(host, "/connect/token", grant, c.ClientId, c.Secret, basic));
        var refreshed = await TokensAsync(await AuthenticatedAsync(host, "/connect/token", RefreshGrant(c.ClientId, tokens.Refresh), c.ClientId, c.Secret, basic));
        var revoked = await AuthenticatedAsync(host, "/connect/revoke", new() { ["client_id"] = c.ClientId, ["token"] = refreshed.Refresh }, c.ClientId, c.Secret, basic);

        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Single(await SessionsAsync(host, c.ClientId));
        await AssertNowhereInDatabaseAsync(host, c.Secret, c.Secret[6..], Basic(c.ClientId, c.Secret).Parameter!);
        var lines = string.Join('\n', logs.Messages);
        Assert.DoesNotContain(c.Secret[6..], lines);
        Assert.DoesNotContain(Basic(c.ClientId, c.Secret).Parameter!, lines);
    }

    // Escenarios: canjear sin secreto o con secreto erróneo; revocar exige autenticación
    [Theory]
    [InlineData("/connect/token", null, false)]
    [InlineData("/connect/token", "dc_cs_wrong", false)]
    [InlineData("/connect/token", "dc_cs_wrong", true)]
    [InlineData("/connect/revoke", null, false)]
    public async Task A_confidential_client_that_does_not_authenticate_is_refused_and_audited(string path, string? secret, bool basic)
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        var grant = await AuthorizedCodeAsync(host, c);
        if (path == "/connect/revoke")
        {
            grant = new() { ["client_id"] = c.ClientId, ["token"] = "whatever" };
        }

        await AssertOAuthErrorAsync(await AuthenticatedAsync(host, path, grant, c.ClientId, secret, basic), HttpStatusCode.Unauthorized, "invalid_client");
        await AuthenticatedAsync(host, path, grant, c.ClientId, secret, basic);

        var entry = Assert.Single(await AuditEntriesAsync(host, FailedAuthentication));
        Assert.Equal(2, entry.RepeatCount);
        Assert.NotNull(entry.TargetId);
        await AssertNowhereInDatabaseAsync(host, "dc_cs_wrong", c.Secret);
    }

    [Fact]
    public async Task Unknown_client_ids_from_one_address_do_not_grow_the_audit()
    {
        await using var host = await StartAsync();
        await SuperadminAsync(host);
        for (var i = 0; i < 4; i++)
        {
            var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "x", ["client_id"] = $"ghost-{i}" };
            await AssertOAuthErrorAsync(await AuthenticatedAsync(host, "/connect/token", form, $"ghost-{i}", "nope", basic: false), HttpStatusCode.Unauthorized, "invalid_client");
        }

        var entry = Assert.Single(await AuditEntriesAsync(host, FailedAuthentication));
        Assert.Equal(4, entry.RepeatCount);
    }

    // Escenarios: PKCE sigue siendo obligatorio; el secreto no se acepta en la URL; client credentials
    [Fact]
    public async Task The_secret_does_not_replace_pkce_nor_the_code_and_is_not_read_from_the_url()
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        var grant = await AuthorizedCodeAsync(host, c);

        var inUrl = await AuthenticatedAsync(host, "/connect/token?client_secret=" + c.Secret, grant, c.ClientId, null, basic: false);
        Assert.False(inUrl.IsSuccessStatusCode);
        var unverified = new Dictionary<string, string>(grant);
        unverified.Remove("code_verifier");
        var withoutVerifier = await AuthenticatedAsync(host, "/connect/token", unverified, c.ClientId, c.Secret, basic: true);
        Assert.Equal(HttpStatusCode.BadRequest, withoutVerifier.StatusCode);
        var credentials = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = c.ClientId };
        await AssertOAuthErrorAsync(await AuthenticatedAsync(host, "/connect/token", credentials, c.ClientId, c.Secret, basic: true),
            HttpStatusCode.BadRequest, "unauthorized_client");
    }

    // Escenario: deshabilitar un cliente confidencial
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_disabled_confidential_client_is_cut_off(bool exchangedBefore)
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);
        var form = await AuthorizedCodeAsync(host, c);
        string? token = null;
        if (exchangedBefore)
        {
            var tokens = await TokensAsync(await AuthenticatedAsync(host, "/connect/token", form, c.ClientId, c.Secret, basic: true));
            token = tokens.Refresh;
            form = RefreshGrant(c.ClientId, token);
        }

        Assert.True((await DisableAsync(host, c.Admin, c.ClientId)).IsSuccessStatusCode);

        var refused = await AuthenticatedAsync(host, "/connect/token", form, c.ClientId, c.Secret, basic: true);
        Assert.False(refused.IsSuccessStatusCode);
        Assert.DoesNotContain("access_token", await refused.Content.ReadAsStringAsync());
        var revocation = new Dictionary<string, string> { ["client_id"] = c.ClientId, ["token"] = token ?? "whatever" };
        // As for a public client: the Sessions are already dead and RFC 7009 answers 200.
        Assert.Equal(HttpStatusCode.OK, (await AuthenticatedAsync(host, "/connect/revoke", revocation, c.ClientId, c.Secret, basic: true)).StatusCode);
        Assert.All(await SessionsAsync(host, c.ClientId), s => Assert.Equal(DeviceCloud.Identity.Application.Ports.SessionStatus.Revoked, s.Status));
    }

    // What OpenIddict does with a public client that sends a secret: it is refused (no behaviour of ours).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_public_client_that_sends_a_secret_is_refused(bool basic)
    {
        await using var host = await StartAsync();
        var (admin, adminId) = await SuperadminAsync(host);
        var clientId = (await JsonAsync(await PostClientAsync(host, admin, "public"))).GetProperty("clientId").GetString()!;
        await SeedConsentFoldersAsync(host);
        var form = await AuthorizedCodeAsync(host, new Confidential(clientId, "not-a-secret", admin, adminId.Value));

        var response = await AuthenticatedAsync(host, "/connect/token", form, clientId, "not-a-secret", basic);

        Assert.False(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    // Escenarios: no se edita el tipo; redirecciones locales no en confidenciales
    [Fact]
    public async Task An_edit_keeps_the_type_the_secret_and_no_loopback()
    {
        await using var host = await StartAsync();
        var c = await RegisterConfidentialAsync(host);

        await AssertProblemAsync(await PatchAsync(host, c.Admin, c.ClientId, new { clientType = "public" }), HttpStatusCode.BadRequest, "client_type_immutable");
        var loopback = await PatchAsync(host, c.Admin, c.ClientId, new { redirectUris = new[] { "http://localhost/callback" } });
        var problem = await JsonAsync(loopback);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_redirect_uri", "loopback_not_allowed_for_confidential"),
            (loopback.StatusCode, problem.GetProperty("code").GetString(), problem.TryGetProperty("reason", out var reason) ? reason.GetString() : null));
        var renamed = await PatchAsync(host, c.Admin, c.ClientId, new { displayName = "Otro nombre" });
        Assert.True(renamed.IsSuccessStatusCode);
        Assert.DoesNotContain(c.Secret, await renamed.Content.ReadAsStringAsync());
        var grant = await AuthorizedCodeAsync(host, c);
        await TokensAsync(await AuthenticatedAsync(host, "/connect/token", grant, c.ClientId, c.Secret, basic: false));
    }

    [Fact]
    public async Task An_unknown_client_type_is_invalid()
    {
        await using var host = await StartAsync();
        var (admin, _) = await SuperadminAsync(host);

        await AssertProblemAsync(await PostClientAsync(host, admin, "secret"), HttpStatusCode.BadRequest, "invalid_request");
    }

    // Escenarios: un admin no crea clientes; una API key o un token de IA tampoco
    [Fact]
    public async Task Only_an_interactive_superadmin_registers_a_confidential_client()
    {
        await using var host = await StartAsync();
        var (_, diego) = await SuperadminAsync(host);
        await SeedUserAsync(host, "ana", DeviceCloud.Identity.Domain.GlobalRole.Admin);

        await AssertProblemAsync(await PostClientAsync(host, await LoginAsync(host, "ana"), "confidential"), HttpStatusCode.Forbidden, "insufficient_role");
        var login = await LoginAsync(host, "diego");
        var session = await host.MintAsync("oauth_client", diego.Value);
        await AssertProblemAsync(await PostClientAsync(host, session, "confidential"), HttpStatusCode.Forbidden, "interactive_session_required");
        await SeedConsentFoldersAsync(host);
        foreach (var (kind, status, code) in new[]
        {
            ("api_key", HttpStatusCode.Forbidden, "interactive_session_required"),
            ("ai", HttpStatusCode.Unauthorized, "token_kind_not_allowed"),
        })
        {
            var issued = await SendAsync(host, HttpMethod.Post, "/api/tokens", new Dictionary<string, object?>
            {
                ["name"] = kind, ["kind"] = kind, ["scopeNodeIds"] = new[] { ConsentFolders[diego.Value] }, ["scopeActions"] = new[] { "read" },
                ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(30),
            }, login);
            Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync());
            var bearer = (await JsonAsync(issued)).GetProperty("token").GetString()!;
            await AssertProblemAsync(await PostClientAsync(host, bearer, "confidential"), status, code);
        }

        Assert.Contains(await AuditEntriesAsync(host, "identity.access.denied"), e => e.RepeatCount > 0);
    }

    // Escenario: los metadatos anuncian los métodos aceptados
    [Fact]
    public async Task The_metadata_announces_exactly_the_accepted_authentication_methods()
    {
        await using var host = await StartAsync();
        using var client = host.SecureClient();

        var metadata = await JsonAsync(await client.GetAsync("/.well-known/openid-configuration"));

        foreach (var name in new[] { "token_endpoint_auth_methods_supported", "revocation_endpoint_auth_methods_supported" })
        {
            Assert.Equal(["client_secret_basic", "client_secret_post", "none"],
                metadata.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("/connect/token")]
    [InlineData("/connect/revoke")]
    public async Task Attempts_with_a_wrong_secret_are_rate_limited(string path)
    {
        await using var host = await StartAsync(settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "3" });
        var form = new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "x", ["token"] = "x", ["client_id"] = "ghost" };

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++)
        {
            statuses.Add((await AuthenticatedAsync(host, path, form, "ghost", "nope", basic: false)).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    }
}
