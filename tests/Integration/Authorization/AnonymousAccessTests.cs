using System.Net;
using System.Text.RegularExpressions;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Review E3: a request without Bearer must never reach a use case. The Host has no fallback policy, so every endpoint has to ask for
/// authentication itself; a forgotten one answers 500 (null principal) or 404 (an existence oracle) instead of 401.
/// </summary>
public sealed class AnonymousAccessTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>The routes under /api that are anonymous on purpose: the caller has no session yet, or the secret travels in the request itself.</summary>
    private static readonly Dictionary<string, string> PublicRoutes = new()
    {
        ["POST /api/auth/login"] = "starts the session: there is no Bearer yet",
        ["POST /api/invitations/inspect"] = "the invitation token in the body is the credential; rate limited",
        ["POST /api/invitations/accept"] = "the invitation token in the body is the credential; rate limited",
        ["GET /api/setup/status"] = "first-run wizard: tells whether the instance is configured, nothing else",
        ["POST /api/setup"] = "first-run wizard: creates the first superadmin with the installation code; 409 once done",
        ["GET /api/content/{ticket}"] = "the ticket in the path is the credential: a video element sends no Authorization (storage.md 12.4)",
        ["HEAD /api/content/{ticket}"] = "same as the GET",
    };

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"anon_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static string Normalize(string pattern) => Regex.Replace(pattern, @"\{(\w+)(:[^}]+)?\}", "{$1}");

    // Escenario: una petición anónima a /permissions/mine es 401, exista o no el Nodo
    [Fact]
    public async Task An_anonymous_request_for_my_permissions_is_401_whether_or_not_the_node_exists()
    {
        await using var host = await StartAsync();
        var client = host.SecureClient();

        var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create("Lucía"), SpaceKind.Shared, new UserId(Guid.NewGuid()), null, null, 30, DateTimeOffset.UtcNow);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);

        var existing = await client.GetAsync($"/api/nodes/{root.Id.Value}/permissions/mine");
        var unknown = await client.GetAsync($"/api/nodes/{Guid.NewGuid()}/permissions/mine");

        Assert.Equal(HttpStatusCode.Unauthorized, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
    }

    // Escenario: ninguna ruta de /api responde a un anónimo con algo que no sea 401, salvo las públicas listadas
    [Fact]
    public async Task Every_api_route_answers_401_to_an_anonymous_request_except_the_listed_public_ones()
    {
        await using var host = await StartAsync();
        var client = host.SecureClient();
        var routes = host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Pattern: Normalize(e.RoutePattern.RawText!))))
            .Where(r => r.Pattern.StartsWith("/api", StringComparison.Ordinal)).Distinct().OrderBy(r => r.Pattern).ThenBy(r => r.Method).ToList();
        Assert.True(routes.Count > 50, $"only {routes.Count} routes found: the sweep is not seeing the Host");
        var seenPublic = new HashSet<string>();
        var failures = new List<string>();

        foreach (var (method, pattern) in routes)
        {
            var key = $"{method} {pattern}";
            if (PublicRoutes.ContainsKey(key))
            {
                seenPublic.Add(key);
                continue;
            }
            var path = Regex.Replace(pattern, @"\{(\w+)\}", m => m.Groups[1].Value.Contains("id", StringComparison.OrdinalIgnoreCase) ? Guid.NewGuid().ToString() : "x");
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                failures.Add($"{key} -> {(int)response.StatusCode}");
        }

        Assert.True(failures.Count == 0, "Anonymous requests that did not get 401:\n" + string.Join("\n", failures));
        Assert.Equal(PublicRoutes.Keys.Order().ToList(), seenPublic.Order().ToList());
    }
}
