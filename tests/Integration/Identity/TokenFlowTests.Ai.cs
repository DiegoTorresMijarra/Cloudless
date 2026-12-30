using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>Issue 0261 (identity.md 15.3, decision U1): <c>dc_ai_</c> Tokens only work on the MCP resource.</summary>
public sealed partial class TokenFlowTests
{
    private const string McpProbe = "/test/mcp-probe";

    /// <summary>A protected route marked as the MCP resource, as <c>/mcp</c> will be (0265).</summary>
    private sealed class McpProbeEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapGet(McpProbe, () => Results.Ok()).RequireAuthorization().WithMetadata(new McpResourceEndpoint()));
        };
    }

    // Anonymous by design: a bearer changes nothing there (see AnonymousAccessTests).
    private static readonly string[] IgnoreTheBearer =
    [
        "POST /api/auth/login", "POST /api/invitations/inspect", "POST /api/invitations/accept", "GET /api/setup/status", "POST /api/setup",
        "GET /api/content/{ticket}", "HEAD /api/content/{ticket}",
    ];

    // The routes come from the Host, so a new one is swept without touching this test.
    [Fact]
    public async Task An_ai_token_is_refused_by_every_REST_route()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var secret = await SeedTokenAsync(host, root, TokenKind.Ai, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));

        var routes = host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : ["GET"])
                .Select(m => (Method: m, Pattern: Regex.Replace(e.RoutePattern.RawText!, @"\{(\*?\w+)(:[^}]+)?\}", "{$1}"))))
            .Select(r => (r.Method, Pattern: r.Pattern.StartsWith('/') ? r.Pattern : "/" + r.Pattern))
            .Where(r => r.Pattern.StartsWith("/api", StringComparison.Ordinal) || r.Pattern == "/connect/userinfo")
            .Distinct().OrderBy(r => r.Pattern).ThenBy(r => r.Method).ToList();
        Assert.True(routes.Count > 50, $"only {routes.Count} routes found: the sweep is not seeing the Host");
        Assert.Contains(routes, r => r.Pattern.StartsWith("/api/uploads", StringComparison.Ordinal));
        using var client = host.SecureClient();
        var accepted = new List<string>();

        foreach (var (method, pattern) in routes.Where(r => !IgnoreTheBearer.Contains($"{r.Method} {r.Pattern}")))
        {
            var path = Regex.Replace(pattern, @"\{\*?(\w+)\}", m => m.Groups[1].Value.Contains("id", StringComparison.OrdinalIgnoreCase) ? Guid.NewGuid().ToString() : "x");
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            if (pattern == "/connect/userinfo" && method == "POST")
                request.Content = new FormUrlEncodedContent([]);
            using var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            var expectsCode = method != "HEAD" && pattern != "/connect/userinfo";
            if (response.StatusCode != HttpStatusCode.Unauthorized || (expectsCode && !text.Contains("\"code\":\"token_kind_not_allowed\"", StringComparison.Ordinal)))
                accepted.Add($"{method} {pattern} -> {(int)response.StatusCode} {text[..Math.Min(text.Length, 80)]}");
        }

        Assert.True(accepted.Count == 0, "Routes that did not refuse the ai Token by its kind:\n" + string.Join("\n", accepted));
    }

    // Escenario: un Token de IA en la API REST
    [Fact]
    public async Task The_refusal_changes_nothing_and_is_audited_once_per_window_while_the_MCP_resource_takes_the_token()
    {
        await using var host = await StartAsync(configureServices: s => s.AddTransient<IStartupFilter, McpProbeEndpoint>());
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var secret = await SeedTokenAsync(host, diego, TokenKind.Ai, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));

        for (var i = 0; i < 3; i++)
        {
            var response = await MeAsync(host, secret);
            Assert.Equal((HttpStatusCode.Unauthorized, "token_kind_not_allowed"), (response.StatusCode, await CodeAsync(response)));
            Assert.Equal("Bearer error=\"invalid_token\"", response.Headers.WwwAuthenticate.ToString());
        }

        var token = Assert.Single(await StoredAsync(host));
        Assert.Null(token.LastUsedAt);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
                .Where(e => e.Action == "identity.access.denied").ToListAsync());
            Assert.Equal("Denied", entry.Outcome.ToString());
            Assert.Equal("Token", entry.PrincipalType.ToString());
            Assert.Equal(token.Id.Value, entry.PrincipalId);
            using var details = JsonDocument.Parse(entry.DetailsJson);
            Assert.Equal("token_kind_not_allowed", details.RootElement.GetProperty("reason").GetString());
            Assert.Equal("api.request", details.RootElement.GetProperty("operation").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, McpProbe, null, secret)).StatusCode);
        Assert.NotNull(Assert.Single(await StoredAsync(host)).LastUsedAt);
    }

    // Escenario: una API key sigue valiendo en REST
    [Fact]
    public async Task An_api_key_still_works_and_a_revoked_ai_token_gets_the_usual_answer()
    {
        await using var host = await StartAsync();
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var key = await SeedTokenAsync(host, diego, TokenKind.ApiKey, DateTimeOffset.UtcNow, TimeSpan.FromDays(30));
        var expired = await SeedTokenAsync(host, diego, TokenKind.Ai, DateTimeOffset.UtcNow.AddDays(-10), TimeSpan.FromDays(1));

        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, key)).StatusCode);
        foreach (var bad in new[] { expired, "dc_ai_abcdefghijkl_notasecret" })
        {
            var response = await MeAsync(host, bad);
            Assert.Equal((HttpStatusCode.Unauthorized, "invalid_token"), (response.StatusCode, await CodeAsync(response)));
        }
    }
}
