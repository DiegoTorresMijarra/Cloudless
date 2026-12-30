using System.Net;
using System.Text;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0265, review round: audited reason and principal, methods and paths, Origin and the remaining credentials.</summary>
public sealed partial class OAuthClientFlowTests
{
    private const string LanResource = "http://192.168.1.10:8080/mcp";

    private static async Task<List<AuditEntry>> McpEntriesAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "mcp.access.denied").ToListAsync();
    }

    /// <summary>Presents one bearer and returns what that refusal, and only it, added to the audit.</summary>
    private static async Task<(string Reason, string Type, Guid? Id)> RefusedAsync(OidcTestHost host, string bearer)
    {
        var before = (await McpEntriesAsync(host)).ToDictionary(e => e.Id, e => e.RepeatCount);
        AssertChallenge(await McpAsync(host, bearer), Refused);
        var entry = Assert.Single(await McpEntriesAsync(host), e => !before.TryGetValue(e.Id, out var count) || count != e.RepeatCount);
        var reason = System.Text.Json.JsonDocument.Parse(entry.DetailsJson).RootElement.GetProperty("data").GetProperty("reason").GetString()!;
        return (reason, entry.PrincipalType, entry.PrincipalId);
    }

    // Escenarios: clave de API, sesion de la PWA y dc.api, con su motivo y su principal
    [Fact]
    public async Task Each_refused_credential_is_audited_with_its_own_reason_and_principal()
    {
        await using var host = await StartMcpAsync();
        var g = await GrantedAsync(host);
        var apiKey = await SeedTokenAsync(host, g.Diego, TokenKind.ApiKey);
        var revokedAi = await AiTokenAsync(host, g.Diego, revoked: true);
        var diego = g.Diego.Value;

        var key = await RefusedAsync(host, apiKey);
        Assert.Equal(("token_kind_not_allowed", "Token"), (key.Reason, key.Type));
        var revoked = await RefusedAsync(host, revokedAi);
        Assert.Equal(("invalid_token", "Token"), (revoked.Reason, revoked.Type));
        Assert.Equal(("wrong_audience", "User", (Guid?)diego), await RefusedAsync(host, g.Admin));
        Assert.Equal(("wrong_audience", "User", (Guid?)diego), await RefusedAsync(host, g.Access));
        Assert.Equal(("wrong_audience", "User", (Guid?)diego), await RefusedAsync(host, await host.MintAsync("device", diego)));
        Assert.Equal(("invalid_token", "Anonymous", (Guid?)null), await RefusedAsync(host, "no-es-un-token"));
    }

    // Token caducado: la firma es buena, asi que se sabe de quien era
    [Fact]
    public async Task An_expired_token_is_refused_in_the_name_of_its_subject()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);
        var expired = await host.MintAsync("oauth_client", mcp.Diego.Value, lifetimeSeconds: -3600);

        Assert.Equal(("invalid_token", "User", (Guid?)mcp.Diego.Value), await RefusedAsync(host, expired));
    }

    // Cliente deshabilitado, refresh token y codigo de autorizacion como bearer
    [Fact]
    public async Task A_disabled_client_a_refresh_token_and_a_code_do_not_enter()
    {
        await using var host = await StartMcpAsync();
        var (admin, browser, clientId) = await McpClientAsync(host);
        using (browser)
        {
            var (verifier, challenge) = Pkce();
            var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, McpResource));
            var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
            AssertChallenge(await McpAsync(host, code), Refused);
            var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), McpResource)));
            AssertChallenge(await McpAsync(host, tokens.Refresh), Refused);
            Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, tokens.Access)).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await DisableAsync(host, admin, clientId)).StatusCode);
            AssertChallenge(await McpAsync(host, tokens.Access), Refused);
        }
    }

    private sealed class RetiredAddress(IIdentitySettings inner) : IIdentitySettings
    {
        public bool Retired { get; set; }

        public IdentitySettingsSnapshot Current => Retired
            ? inner.Current with { PublicUrls = [.. inner.Current.PublicUrls.Take(1)] }
            : inner.Current;
    }

    // La audiencia de una PublicUrl retirada deja de valer
    [Fact]
    public async Task The_audience_of_a_retired_public_url_is_wrong_audience()
    {
        RetiredAddress? settings = null;
        await using var host = await StartAsync(configure: s =>
        {
            s.AddMcpServer().WithTools<WhoTools>();
            var inner = s.Last(d => d.ServiceType == typeof(IIdentitySettings));
            s.Remove(inner);
            s.AddSingleton<IIdentitySettings>(sp => settings = new RetiredAddress((IIdentitySettings)(inner.ImplementationInstance
                ?? inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!))));
        });
        var (_, browser, clientId) = await McpClientAsync(host);
        using (browser)
        {
            var (verifier, challenge) = Pkce();
            var requestId = await ConsentRequiredAsync(browser, McpAuthorizeUrl(clientId, McpScope, challenge, LanResource));
            var code = Query(await ApproveAsync(browser, requestId, approve: true), "code")!;
            var tokens = await TokensAsync(await TokenAsync(host, With(CodeGrant(clientId, LoopbackRequest, code, verifier), LanResource)));
            Assert.Equal(HttpStatusCode.OK, (await McpAsync(host, tokens.Access)).StatusCode);

            settings!.Retired = true;
            Assert.Equal("wrong_audience", (await RefusedAsync(host, tokens.Access)).Reason);
        }
    }

    [Fact]
    public async Task Repeated_refusals_are_aggregated_and_a_reduced_scope_applies_to_the_same_token()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);

        await RefusedAsync(host, "no-es-un-token");
        await RefusedAsync(host, "no-es-un-token");
        Assert.Equal(2, Assert.Single(await McpEntriesAsync(host)).RepeatCount);

        foreach (string[] actions in new[] { new[] { "read", "write" }, ["read"] })
        {
            var grant = (await GrantAsync(host, mcp.Diego, mcp.ClientId))!;
            var version = grant.Version;
            grant.Update([Guid.NewGuid()], actions, [], requireOutOfBandApproval: false, maxNodes: 50, DateTimeOffset.UtcNow);
            Assert.True(await WithAsync<IClientGrantRepository, bool>(host, g => g.UpdateIfVersionAsync(grant, version, CancellationToken.None)));
            var seen = (await WhoAsync(host, mcp.Access)).GetProperty("actions").EnumerateArray().Select(a => a.GetString()!);
            Assert.Equal(actions, seen.Order(StringComparer.Ordinal));
        }
    }

    private static Task<HttpContext> RawAsync(OidcTestHost host, string method, string path, string? bearer = null,
        string? contentType = null, params string[] origin) => host.Factory.Server.SendAsync(context =>
    {
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("nube.example.org");
        context.Request.Path = path;
        context.Request.Headers.Accept = "application/json, text/event-stream";
        if (bearer is not null) context.Request.Headers.Authorization = $"Bearer {bearer}";
        if (origin.Length > 0) context.Request.Headers.Origin = origin;
        if (method == "POST")
        {
            var body = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
            context.Request.ContentType = contentType ?? "application/json";
            context.Request.ContentLength = body.Length;
            context.Request.Body = new MemoryStream(body);
        }
    });

    [Fact]
    public async Task A_valid_credential_gets_405_415_or_404_and_never_401()
    {
        await using var host = await StartMcpAsync();
        var mcp = await McpTokenAsync(host);
        var ai = await AiTokenAsync(host, mcp.Diego);
        var seen = new List<string>();
        var expected = new List<string>();
        async Task Check(string method, string path, string? bearer, int status, string who, string? contentType = null)
        {
            var code = (await RawAsync(host, method, path, bearer, contentType)).Response.StatusCode;
            seen.Add($"{who} {method} {path} {code}");
            expected.Add($"{who} {method} {path} {status}");
        }

        foreach (var (who, bearer) in new[] { ("ai", ai), ("oauth", mcp.Access) })
        {
            foreach (var method in new[] { "GET", "HEAD", "DELETE", "OPTIONS" }) await Check(method, "/mcp", bearer, 405, who);
            await Check("POST", "/mcp", bearer, 415, who, "text/plain");
            foreach (var path in new[] { "/mcp/x", "/mcp/sse", "/mcp/message" }) await Check("GET", path, bearer, 404, who);
            await Check("GET", MetadataPath, bearer, 200, who);
        }
        foreach (var path in new[] { "/mcp/x", MetadataPath }) await Check("GET", path, null, path == MetadataPath ? 200 : 404, "anonymous");
        // The exception is by segments: anything that only starts like /mcp is still REST.
        await Check("GET", "/mcpx", ai, 401, "ai");
        await Check("GET", "/api/v1/nodes", ai, 401, "ai");

        Assert.Equal(expected, seen);
        Assert.Equal(2, (await DetailsAsync(host, "identity.access.denied")).Count); // only the two REST calls
        Assert.Empty(await McpEntriesAsync(host));
    }

    // Q156 (a)
    [Fact]
    public async Task A_foreign_Origin_is_403_on_mcp_and_ignored_on_the_metadata()
    {
        await using var host = await StartMcpAsync();
        var (_, diego) = await SuperadminAsync(host);
        var ai = await AiTokenAsync(host, diego);
        async Task<int> Post(string? bearer, params string[] origin) => (await RawAsync(host, "POST", "/mcp", bearer, null, origin)).Response.StatusCode;

        Assert.Equal(200, await Post(ai));
        Assert.Equal(200, await Post(ai, "https://nube.example.org"));
        Assert.Equal(200, await Post(ai, "http://192.168.1.10:8080"));
        foreach (string[] origin in new[] { new[] { "https://evil.example.com" }, ["http://nube.example.org"], ["https://nube.example.org:8443"],
            ["null"], ["https://nube.example.org/"], ["https://nube.example.org", "https://nube.example.org"] })
        {
            var refused = await RawAsync(host, "POST", "/mcp", ai, null, origin);
            Assert.Equal((403, null), (refused.Response.StatusCode, refused.Response.ContentType));
            Assert.Equal(403, await Post(null, origin));
        }
        Assert.Equal(200, (await RawAsync(host, "GET", MetadataPath, origin: "https://evil.example.com")).Response.StatusCode);
    }

    [Fact]
    public async Task A_blank_Authorization_header_is_no_credential()
    {
        await using var host = await StartMcpAsync();

        foreach (var header in new[] { "", "   " })
        {
            var response = await host.Factory.Server.SendAsync(context =>
            {
                context.Request.Method = "POST";
                context.Request.Scheme = "https";
                context.Request.Host = new HostString("nube.example.org");
                context.Request.Path = "/mcp";
                context.Request.ContentType = "application/json";
                context.Request.Headers.Authorization = header;
            });
            Assert.Equal((401, Challenge), (response.Response.StatusCode, response.Response.Headers.WWWAuthenticate.ToString()));
        }
        Assert.Empty(await McpEntriesAsync(host));
    }
}
