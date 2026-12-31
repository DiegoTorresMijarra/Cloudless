using System.Net;
using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0217 (decision U1): the REST API of Nodes and Storage is closed to Device Sessions over the real Host, with a linked Device; the backup
/// protocol and the restore of the agent stay open.
/// </summary>
public sealed partial class RestoreEndpointsTests
{
    private static async Task<List<(string Action, string Outcome, string Principal, Guid? NodeId, int Times)>> RestDenialsAsync(World w) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.access.denied" || e.Action == "authorization.access.denied").ToListAsync()))
        .Where(e => e.DetailsJson.Contains("session_kind_not_allowed"))
        .Select(e => (e.Action, e.Outcome.ToString()!.ToLowerInvariant(), e.PrincipalType.ToString()!.ToLowerInvariant(), e.NodeId, e.RepeatCount))
        .ToList();

    private static async Task<string> AiTokenAsync(World w, Guid node)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new DeviceCloud.Identity.Domain.UserId(w.Lucia), TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                TokenScope.Create([node], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), Ct);
        return generated.Secret;
    }

    // Escenarios: la Sesion Device ya no usa la API de Nodos; existe o no el Nodo, la respuesta es la misma; tampoco escribe ni lista
    [Fact]
    public async Task A_Device_Session_is_403_on_the_Node_API_before_the_Node_is_resolved()
    {
        await using var w = await StartAsync();
        var file = await CommitAsync(w, w.Portatil.Root, "a.txt", "a"u8.ToArray());
        var bearer = w.Portatil.Bearer;

        async Task<string> ForbiddenAsync(HttpMethod method, string path, object? body = null)
        {
            var response = await SendAsync(w.Host, method, path, body, bearer);
            await AssertCodeAsync(response, HttpStatusCode.Forbidden, "session_kind_not_allowed");
            var problem = await JsonAsync(response);
            return problem.GetProperty("title").GetString() + "|" + problem.GetProperty("status").GetInt32();
        }

        var existing = await ForbiddenAsync(HttpMethod.Get, $"/api/nodes/{file.NodeId}");
        Assert.Equal(existing, await ForbiddenAsync(HttpMethod.Get, $"/api/nodes/{Guid.NewGuid()}"));
        await ForbiddenAsync(HttpMethod.Patch, $"/api/nodes/{w.Portatil.Root}", new { name = "otro" });
        await ForbiddenAsync(HttpMethod.Delete, $"/api/nodes/{w.Portatil.Root}");
        await ForbiddenAsync(HttpMethod.Get, "/api/spaces");
        await ForbiddenAsync(HttpMethod.Get, "/api/me/shared");
        await ForbiddenAsync(HttpMethod.Get, $"/api/nodes/{w.Portatil.Root}/permissions/mine");

        var root = await InScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(new NodeId(w.Portatil.Root), Ct));
        Assert.Equal(("Portátil", StorageNodeState.Active.ToString()), (root!.Name.Value, root.State.ToString()));
        var denials = await RestDenialsAsync(w);
        Assert.All(denials, d => Assert.Equal(("denied", "device", (Guid?)null), (d.Outcome, d.Principal, d.NodeId)));
        Assert.Equal([("authorization.access.denied", 1), ("storage.access.denied", 6)],
            denials.GroupBy(d => d.Action).Select(g => (g.Key, g.Sum(d => d.Times))).OrderBy(g => g.Key));
        Assert.Single(denials, d => d.Action == "storage.access.denied"); // aggregated
    }

    // Escenario: la PWA y los Tokens no cambian
    [Fact]
    public async Task A_Pwa_Session_a_Token_and_an_OAuth_client_still_read_the_Node()
    {
        await using var w = await StartAsync();
        var path = $"/api/nodes/{w.Portatil.Root}";
        await w.Host.SeedGrantAsync(w.Lucia, OidcTestHost.MinterClient, w.Portatil.Root);
        var oauth = await w.Host.MintAsync("oauth_client", w.Lucia);

        foreach (var bearer in new[] { w.Pwa, await AiTokenAsync(w, w.Portatil.Root), oauth })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Host, HttpMethod.Get, path, null, bearer)).StatusCode);
        Assert.Empty(await RestDenialsAsync(w));
    }

    /// <summary>The only routes a Device Session may use (0217). Anything else must answer 401 or 403 to it.</summary>
    private static readonly HashSet<string> OpenToDevices =
    [
        "POST /connect/token",
        "GET /api/backup/protocol",
        "GET /api/backup/device/jobs",
        "POST /api/backup/device/restore/listing",
        "GET /api/backup/device/restore/roots",
        "GET /api/backup/device/restore/content/{versionId:guid}",
        "GET /api/backup/device/restore/files/{nodeId:guid}/versions",
        "POST /api/backup/runs",
        "GET /api/backup/runs/{id:guid}",
        "POST /api/backup/runs/{id:guid}/cancel",
        "POST /api/backup/runs/{id:guid}/complete",
        "POST /api/backup/runs/{id:guid}/manifest",
        "POST /api/backup/runs/{id:guid}/plan/close",
        "POST /api/backup/runs/{id:guid}/replans",
        "GET /api/backup/runs/{id:guid}/uploads",
        "GET /api/uploads/limits",
        "GET /api/uploads/{uploadId}",
        "POST /api/uploads/{uploadId}/finalize",
        "POST /api/devices/me/unlink",
        "GET /api/agent-releases",
        "GET /api/agent-releases/packages/{fileName}",
        // Served by a middleware (MountedAsMiddleware): the Device uploads with tus and may revoke its own token.
        "POST /uploads",
        "HEAD /uploads/{uploadId}",
        "PATCH /uploads/{uploadId}",
        "DELETE /uploads/{uploadId}",
        "POST /connect/revoke",
        // Not in the list of the issue: they only tell the principal who it is (identity.md, GET /api/me and userinfo), no Node data.
        "GET /api/me",
        "GET /connect/userinfo",
        "POST /connect/userinfo",
    ];

    /// <summary>Routes that take no principal at all: they answer the same with or without a Device token.</summary>
    private static readonly HashSet<string> Anonymous =
    [
        "POST /api/auth/login",
        "POST /api/invitations/accept",
        "POST /api/invitations/inspect",
        "GET /api/setup/status",
        "GET /health",
        "GET /health/ready",
        "GET /connect/authorize",
        "GET /.well-known/oauth-protected-resource/mcp", // public metadata (RFC 9728)
        "OPTIONS /uploads",
    ];

    /// <summary>
    /// Routes served by a middleware, which the endpoint table does not list: tus at /uploads (ingest.md 6) and the revocation of OpenIddict.
    /// A new middleware that answers a route has to be added here by hand.
    /// </summary>
    private static readonly (string Method, string Pattern)[] MountedAsMiddleware =
    [
        ("OPTIONS", "/uploads"),
        ("POST", "/uploads"),
        ("HEAD", "/uploads/{uploadId}"),
        ("PATCH", "/uploads/{uploadId}"),
        ("DELETE", "/uploads/{uploadId}"),
        ("POST", "/connect/revoke"),
    ];

    private static readonly string[] SessionKindCodes = ["session_kind_not_allowed", "interactive_session_required", "device_session_required"];

    /// <summary>Calls every registered endpoint with the Device token; returns the routes that break the classification and how many were walked.</summary>
    private static async Task<(List<string> Violations, int Walked)> WalkRoutesAsync(World w)
    {
        var routes = w.Host.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => (Method: method, Pattern: "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Where(r => !r.Pattern.StartsWith("/test/", StringComparison.Ordinal))
            .Concat(MountedAsMiddleware)
            .Distinct()
            .OrderBy(r => r.Pattern.EndsWith("/unlink", StringComparison.Ordinal)) // unlinking ends the Session: last
            .ThenBy(r => r.Pattern, StringComparer.Ordinal)
            .ToList();

        var violations = new List<string>();
        foreach (var (method, pattern) in routes)
        {
            var name = $"{method} {pattern}";
            var path = System.Text.RegularExpressions.Regex.Replace(pattern, @"\{[^}]*\}", _ => Guid.NewGuid().ToString());
            var response = await RequestAsync(w, new HttpMethod(method), path, w.Portatil.Bearer, method is "GET" or "HEAD" ? null : new { });
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync();
            var refused = status is 401 or 403;

            if (OpenToDevices.Contains(name))
            {
                if (status == 401 || status == 403 && SessionKindCodes.Any(text.Contains))
                    violations.Add($"{name}: open to Devices but answered {status} {text}");
            }
            else if (!Anonymous.Contains(name) && !refused)
            {
                violations.Add($"{name}: not classified and answered {status}");
            }
        }

        return (violations, routes.Count);
    }

    // Escenario: el protocolo de backup sigue funcionando (tabla de rutas)
    [Fact]
    public async Task Only_the_allowed_routes_answer_a_Device_Session()
    {
        await using var w = await StartAsync();

        var (violations, walked) = await WalkRoutesAsync(w);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
        Assert.True(walked > 80, $"Only {walked} routes walked.");
    }

    private sealed class UnguardedNodeRoute : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e => e.MapGet("/api/nodes/{id}/probe", () => Results.Ok()).RequireCurrentPrincipal());
        };
    }

    // Escenario: una ruta nueva sin clasificar hace fallar la prueba
    [Fact]
    public async Task A_new_route_without_the_policy_is_reported_by_name()
    {
        await using var w = await StartAsync(extra: s => s.AddTransient<IStartupFilter, UnguardedNodeRoute>());

        var (violations, _) = await WalkRoutesAsync(w);

        Assert.Equal(["GET /api/nodes/{id}/probe: not classified and answered 200"], violations);
    }
}
