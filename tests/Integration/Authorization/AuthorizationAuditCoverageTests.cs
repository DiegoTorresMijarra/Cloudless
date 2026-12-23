using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0096 (ADR-0007, ADR-0017): the audit coverage of Authorization as a whole, with the real Host and PostgreSQL. Every mutating
/// endpoint of authorization.md 10 writes the action of the catalog of 8.2; every 403 of an Authorization endpoint writes
/// <c>authorization.access.denied</c>; the risk accepted in E2 (Q37) is closed (an admin without assignment gets 403 on a Space of a user, and
/// with one the access is audited, aggregated); normal reads write nothing; and no entry carries secrets. The routes are discovered from the
/// Host and compared with the list the sweeps walk, so a new endpoint fails the canary until the sweeps cover it. The clock is stopped:
/// the aggregation windows (8.3) are exact and no test waits.
/// </summary>
public sealed class AuthorizationAuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>Every route of Authorization (authorization.md 10.1 to 10.4). A new one fails the canary until the sweeps cover it.</summary>
    private static readonly string[] AllRoutes =
    [
        "GET /api/acl/templates", "GET /api/nodes/{id}/acl", "PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}",
        "DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}", "PUT /api/nodes/{id}/acl/inheritance",
        "GET /api/nodes/{id}/permissions", "GET /api/nodes/{id}/permissions/mine", "GET /api/me/shared", "GET /api/directory/principals",
        "GET /api/admin/groups", "POST /api/admin/groups", "GET /api/admin/groups/{id}", "PATCH /api/admin/groups/{id}", "DELETE /api/admin/groups/{id}",
        "PUT /api/admin/groups/{id}/members/{userId}", "DELETE /api/admin/groups/{id}/members/{userId}",
        "GET /api/admin/admins/{adminId}/assignments", "PUT /api/admin/admins/{adminId}/assignments/spaces/{spaceId}",
        "DELETE /api/admin/admins/{adminId}/assignments/spaces/{spaceId}", "PUT /api/admin/admins/{adminId}/assignments/users/{userId}",
        "DELETE /api/admin/admins/{adminId}/assignments/users/{userId}", "GET /api/admin/assignments", "GET /api/me/assignments",
        "GET /api/admin/audit",
    ];

    /// <summary>The routes that have no 403 of their own: a template list, the own permissions, the own shares and a directory every user may search.</summary>
    private static readonly string[] WithoutDenial =
    [
        "GET /api/acl/templates", "GET /api/nodes/{id}/permissions/mine", "GET /api/me/shared", "GET /api/directory/principals",
    ];

    private static readonly Regex AuthorizationRoute = new(
        @"^/api/(acl/|nodes/\{id\}/(acl|permissions)(/|$)|admin/groups|admin/admins/\{adminId\}/assignments|admin/assignments|me/(assignments|shared)$|directory/|admin/audit$)",
        RegexOptions.Compiled);

    private static readonly DateTimeOffset Start = new(DateTime.UtcNow.Date.AddHours(DateTime.UtcNow.Hour), TimeSpan.Zero);

    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Person(Guid Id, string Bearer);

    private sealed class World
    {
        public required OidcTestHost Host { get; init; }
        public required string ConnectionString { get; init; }
        public required Person Root { get; init; }
        public required Person Lucia { get; init; }
        public required Person Pablo { get; init; }
        public required Person Marta { get; init; }
        public Guid Space { get; set; }
        public Guid SpaceRoot { get; set; }
        public Guid Fotos { get; set; }
        public Guid Docs { get; set; }
        public List<string> Bearers => [Root.Bearer, Lucia.Bearer, Pablo.Bearer, Marta.Bearer];

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string bearer) => IdentityHttp.SendAsync(Host, method, path, body, bearer);

        /// <summary>A principal with no row and no permission: a minted PWA session of role user.</summary>
        public async Task<Person> StrangerAsync(string role = "user")
        {
            var id = Guid.NewGuid();
            return new Person(id, await Host.MintAsync("pwa", id, role: role));
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"authaudit_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, clock: new StoppedClock(Start),
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        async Task<Person> Seed(string name, IdentityRole role)
        {
            var id = (await SeedUserAsync(host, name, role)).Value;
            return new Person(id, await host.MintAsync("pwa", id, role: role == IdentityRole.Superadmin ? "superadmin" : role == IdentityRole.Admin ? "admin" : "user"));
        }
        var w = new World
        {
            Host = host, ConnectionString = connectionString, Root = await Seed("root", IdentityRole.Superadmin), Lucia = await Seed("lucia", IdentityRole.User),
            Pablo = await Seed("pablo", IdentityRole.User), Marta = await Seed("marta", IdentityRole.Admin),
        };
        var created = await w.SendAsync(HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = w.Lucia.Id }, w.Root.Bearer);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        w.Space = body.GetProperty("id").GetGuid();
        w.SpaceRoot = body.GetProperty("rootNodeId").GetGuid();
        w.Fotos = await FolderAsync(w, w.SpaceRoot, "Fotos");
        w.Docs = await FolderAsync(w, w.SpaceRoot, "Docs");
        return w;
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await w.SendAsync(HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Lucia.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private sealed record Entry(Guid Id, string PrincipalType, Guid? PrincipalId, string Action, Guid? NodeId, Guid? SpaceId, Guid? TargetId, string Outcome, JsonElement Data, string Raw, int RepeatCount);

    private static async Task<List<Entry>> EntriesAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return rows.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
            return new Entry(e.Id, e.PrincipalType, e.PrincipalId, e.Action, e.NodeId, e.SpaceId, e.TargetId, e.Outcome,
                json.TryGetProperty("data", out var data) ? data : default, e.DetailsJson, e.RepeatCount);
        }).ToList();
    }

    private static string Normalize(string pattern) => Regex.Replace(pattern, @"\{(\w+):[^}]+\}", "{$1}");

    private static HashSet<string> ActualRoutes(OidcTestHost host) =>
        host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, Path: Normalize(e.RoutePattern.RawText!))))
            .Where(r => AuthorizationRoute.IsMatch(r.Path)).Select(r => $"{r.Method} {r.Path}").ToHashSet();

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString();

    /// <summary>No entry may carry file content, a local path of the Device or a secret (arquitectura 4).</summary>
    private static void AssertNoSensitiveData(IEnumerable<Entry> entries, IEnumerable<string> secrets)
    {
        var forbidden = new List<string> { Password, "Bearer ", "client_secret", "refresh_token", "password", "secret" };
        forbidden.AddRange(secrets);
        var localPath = new Regex(@"[A-Za-z]:\\|\\\\|/storage/emulated|/sdcard|/home/|/Users/|/mnt/|/data/user/|file://", RegexOptions.Compiled);
        var list = entries.ToList();
        Assert.NotEmpty(list);
        foreach (var e in list)
        {
            Assert.DoesNotContain(forbidden, f => e.Raw.Contains(f, StringComparison.OrdinalIgnoreCase));
            var path = localPath.Match(e.Raw);
            Assert.False(path.Success, $"{e.Action} carries a local path: {path.Value} in {e.Raw}");
        }
    }

    // ---- the canary of the routes -------------------------------------------------------------------------------------------------

    // Escenario: la lista de endpoints de authorization.md 10 es la que recorren los barridos
    [Fact]
    public async Task The_routes_of_Authorization_are_exactly_the_ones_the_sweeps_cover()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);

        var actual = ActualRoutes(w.Host);

        Assert.Equal(AllRoutes.Order().ToList(), actual.Order().ToList());
        Assert.Subset(AllRoutes.ToHashSet(), WithoutDenial.ToHashSet());
    }

    // The detector of sensitive data must fire, or the sweeps below prove nothing.
    [Fact]
    public void The_sensitive_data_detector_flags_a_secret_a_password_and_a_local_path()
    {
        Entry With(string raw) => new(Guid.NewGuid(), "User", null, "authorization.x.y", null, null, null, "Succeeded", default, raw, 1);

        Assert.ThrowsAny<Exception>(() => AssertNoSensitiveData([With("{\"data\":{\"token\":\"s3cr3t-value\"}}")], ["s3cr3t-value"]));
        Assert.ThrowsAny<Exception>(() => AssertNoSensitiveData([With("{\"data\":{\"x\":\"Bearer abc\"}}")], []));
        Assert.ThrowsAny<Exception>(() => AssertNoSensitiveData([With("{\"data\":{\"path\":\"/home/lucia/Fotos\"}}")], []));
        AssertNoSensitiveData([With("{\"outcome\":\"Succeeded\",\"data\":{\"spaceId\":\"1\"}}")], ["s3cr3t-value"]);
    }

    private sealed class Cleanup(World w) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(w.ConnectionString));
            await w.Host.DisposeAsync();
        }
    }

    // ---- every mutation ----------------------------------------------------------------------------------------------------------

    // Escenario: cada mutación se audita
    [Fact]
    public async Task Every_successful_mutation_writes_exactly_its_catalog_action_with_principal_target_and_outcome()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);
        var covered = new HashSet<string>();

        // Runs one operation and checks the entries it adds: the expected actions and no others, once each, all Succeeded, by the principal.
        async Task Step(string route, HttpMethod method, string path, object? body, Person who, HttpStatusCode status, params (string Action, Guid? Node, Guid? Target)[] expected)
        {
            covered.Add(route);
            var before = (await EntriesAsync(w.Host)).Select(e => e.Id).ToHashSet();

            var response = await w.SendAsync(method, path, body, who.Bearer);

            Assert.True(response.StatusCode == status, $"{route} answered {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            var added = (await EntriesAsync(w.Host)).Where(e => !before.Contains(e.Id)).ToList();
            Assert.Equal(expected.Select(e => e.Action).Order().ToList(), added.Select(e => e.Action).Order().ToList());
            foreach (var (action, node, target) in expected)
            {
                var entry = added.Single(e => e.Action == action);
                Assert.Equal(("User", (Guid?)who.Id, "Succeeded"), (entry.PrincipalType, entry.PrincipalId, entry.Outcome));
                Assert.Equal(node, entry.NodeId);
                // Guid.Empty: the target is the id the operation has just created.
                if (target == Guid.Empty) Assert.NotNull(entry.TargetId); else Assert.Equal(target, entry.TargetId);
            }
        }

        var acl = $"/api/nodes/{w.Fotos}/acl";
        // ACL of a Node (10.1)
        await Step("PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}", HttpMethod.Put, $"{acl}/entries/user/{w.Pablo.Id}", new { allow = new[] { "read" }, deny = Array.Empty<string>() },
            w.Lucia, HttpStatusCode.Created, (AuthorizationAuditActions.AceSet, w.Fotos, w.Pablo.Id));
        await Step("DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}", HttpMethod.Delete, $"{acl}/entries/user/{w.Pablo.Id}", null,
            w.Lucia, HttpStatusCode.OK, (AuthorizationAuditActions.AceRemoved, w.Fotos, w.Pablo.Id));
        await Step("PUT /api/nodes/{id}/acl/inheritance", HttpMethod.Put, $"{acl}/inheritance", new { inherit = false },
            w.Lucia, HttpStatusCode.NoContent, (AuthorizationAuditActions.InheritanceCut, w.Fotos, null));
        await Step("PUT /api/nodes/{id}/acl/inheritance", HttpMethod.Put, $"{acl}/inheritance", new { inherit = true },
            w.Lucia, HttpStatusCode.NoContent, (AuthorizationAuditActions.InheritanceRestored, w.Fotos, null));

        // Groups (10.2)
        var created = await w.SendAsync(HttpMethod.Post, "/api/admin/groups", new { name = "Familia" }, w.Root.Bearer);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = (await JsonAsync(created)).GetProperty("id").GetGuid();
        // The creation above is the one to check: replay it under another name inside Step so the entry is measured on its own.
        await Step("POST /api/admin/groups", HttpMethod.Post, "/api/admin/groups", new { name = "Amigos" }, w.Root, HttpStatusCode.Created, (AuthorizationAuditActions.GroupCreated, null, Guid.Empty));
        await Step("PATCH /api/admin/groups/{id}", HttpMethod.Patch, $"/api/admin/groups/{group}", new { name = "Familia cercana" }, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.GroupRenamed, null, group));
        await Step("PUT /api/admin/groups/{id}/members/{userId}", HttpMethod.Put, $"/api/admin/groups/{group}/members/{w.Pablo.Id}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.GroupMemberAdded, null, w.Pablo.Id));
        await Step("DELETE /api/admin/groups/{id}/members/{userId}", HttpMethod.Delete, $"/api/admin/groups/{group}/members/{w.Pablo.Id}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.GroupMemberRemoved, null, w.Pablo.Id));
        await Step("DELETE /api/admin/groups/{id}", HttpMethod.Delete, $"/api/admin/groups/{group}", new { confirm = true }, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.GroupDeleted, null, group));

        // Admin assignments (10.3)
        var assignments = $"/api/admin/admins/{w.Marta.Id}/assignments";
        await Step("PUT /api/admin/admins/{adminId}/assignments/spaces/{spaceId}", HttpMethod.Put, $"{assignments}/spaces/{w.Space}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.AdminAssignmentCreated, null, w.Marta.Id));
        await Step("PUT /api/admin/admins/{adminId}/assignments/users/{userId}", HttpMethod.Put, $"{assignments}/users/{w.Pablo.Id}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.AdminAssignmentCreated, null, w.Marta.Id));
        await Step("DELETE /api/admin/admins/{adminId}/assignments/users/{userId}", HttpMethod.Delete, $"{assignments}/users/{w.Pablo.Id}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.AdminAssignmentRemoved, null, w.Marta.Id));
        await Step("DELETE /api/admin/admins/{adminId}/assignments/spaces/{spaceId}", HttpMethod.Delete, $"{assignments}/spaces/{w.Space}", null, w.Root, HttpStatusCode.NoContent, (AuthorizationAuditActions.AdminAssignmentRemoved, null, w.Marta.Id));

        var mutating = AllRoutes.Where(r => !r.StartsWith("GET ", StringComparison.Ordinal)).Order().ToList();
        Assert.Equal(mutating, covered.Order().ToList());
        var entries = await EntriesAsync(w.Host);
        AssertNoSensitiveData(entries.Where(e => e.Action.StartsWith("authorization.", StringComparison.Ordinal)), w.Bearers);
    }

    // ---- every denial ----------------------------------------------------------------------------------------------------------

    // Escenario: cada denegación se audita
    [Fact]
    public async Task Every_Authorization_endpoint_denies_a_principal_without_permission_and_aggregates_three_denials_into_one_entry()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);
        var group = await CreateGroupAsync(w);
        var acl = $"/api/nodes/{w.Fotos}/acl";
        var assignments = $"/api/admin/admins/{w.Marta.Id}/assignments";
        var someone = Guid.NewGuid();

        var attempts = new (string Route, HttpMethod Method, string Path, object? Body)[]
        {
            ("GET /api/nodes/{id}/acl", HttpMethod.Get, acl, null),
            ("PUT /api/nodes/{id}/acl/entries/{principalType}/{principalId}", HttpMethod.Put, $"{acl}/entries/user/{w.Pablo.Id}", new { allow = new[] { "read" }, deny = Array.Empty<string>() }),
            ("DELETE /api/nodes/{id}/acl/entries/{principalType}/{principalId}", HttpMethod.Delete, $"{acl}/entries/user/{w.Pablo.Id}", null),
            ("PUT /api/nodes/{id}/acl/inheritance", HttpMethod.Put, $"{acl}/inheritance", new { inherit = false }),
            ("GET /api/nodes/{id}/permissions", HttpMethod.Get, $"/api/nodes/{w.Fotos}/permissions", null),
            ("GET /api/admin/groups", HttpMethod.Get, "/api/admin/groups", null),
            ("POST /api/admin/groups", HttpMethod.Post, "/api/admin/groups", new { name = "Intruso" }),
            ("GET /api/admin/groups/{id}", HttpMethod.Get, $"/api/admin/groups/{group}", null),
            ("PATCH /api/admin/groups/{id}", HttpMethod.Patch, $"/api/admin/groups/{group}", new { name = "Robado" }),
            ("DELETE /api/admin/groups/{id}", HttpMethod.Delete, $"/api/admin/groups/{group}", new { confirm = true }),
            ("PUT /api/admin/groups/{id}/members/{userId}", HttpMethod.Put, $"/api/admin/groups/{group}/members/{w.Pablo.Id}", null),
            ("DELETE /api/admin/groups/{id}/members/{userId}", HttpMethod.Delete, $"/api/admin/groups/{group}/members/{w.Pablo.Id}", null),
            ("GET /api/admin/admins/{adminId}/assignments", HttpMethod.Get, assignments, null),
            ("PUT /api/admin/admins/{adminId}/assignments/spaces/{spaceId}", HttpMethod.Put, $"{assignments}/spaces/{w.Space}", null),
            ("DELETE /api/admin/admins/{adminId}/assignments/spaces/{spaceId}", HttpMethod.Delete, $"{assignments}/spaces/{w.Space}", null),
            ("PUT /api/admin/admins/{adminId}/assignments/users/{userId}", HttpMethod.Put, $"{assignments}/users/{someone}", null),
            ("DELETE /api/admin/admins/{adminId}/assignments/users/{userId}", HttpMethod.Delete, $"{assignments}/users/{someone}", null),
            ("GET /api/admin/assignments", HttpMethod.Get, $"/api/admin/assignments?spaceId={w.Space}", null),
            ("GET /api/me/assignments", HttpMethod.Get, "/api/me/assignments", null),
            ("GET /api/admin/audit", HttpMethod.Get, "/api/admin/audit", null),
        };
        Assert.Equal(AllRoutes.Except(WithoutDenial).Order().ToList(), attempts.Select(a => a.Route).Order().ToList());

        var report = new List<string>();
        foreach (var (route, method, path, body) in attempts)
        {
            // A stranger cannot read the Node: its routes answer as for an unknown one (Q90); the others are 403.
            var expected = path.StartsWith("/api/nodes/", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden;
            // A principal of its own per route: the aggregation key includes the principal, so each route owns exactly one entry.
            var stranger = await w.StrangerAsync();
            for (var i = 0; i < 3; i++)
            {
                var response = await w.SendAsync(method, path, body, stranger.Bearer);
                if (response.StatusCode != expected)
                    report.Add($"{route} answered {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }
            var mine = (await EntriesAsync(w.Host)).Where(e => e.PrincipalId == stranger.Id).ToList();
            var denials = mine.Where(e => e.Action == AuthorizationAuditActions.AccessDenied).ToList();
            if (denials.Sum(e => e.RepeatCount) != 3)
                report.Add($"{route}: authorization.access.denied RepeatCount {denials.Sum(e => e.RepeatCount)} in {denials.Count} entries (the rest: {string.Join(",", mine.Select(e => e.Action).Distinct())})");
            else if (denials.Count != 1 || denials[0].Outcome != "Denied")
                report.Add($"{route}: {denials.Count} entries, outcome {denials.FirstOrDefault()?.Outcome}");
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
        AssertNoSensitiveData((await EntriesAsync(w.Host)).Where(e => e.Action == AuthorizationAuditActions.AccessDenied), w.Bearers);
    }

    private static async Task<Guid> CreateGroupAsync(World w)
    {
        var response = await w.SendAsync(HttpMethod.Post, "/api/admin/groups", new { name = "Familia" }, w.Root.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    // ---- the risk of E2 (Q37) --------------------------------------------------------------------------------------------------------

    // Escenario: el riesgo de E2 está cerrado: un admin sin asignación no alcanza el Espacio de Lucía
    [Fact]
    public async Task An_admin_without_assignment_gets_404_node_not_found_on_every_Storage_Node_endpoint_of_the_Space()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);
        var node = w.Fotos;
        var attempts = new (string Route, HttpMethod Method, string Path, object? Body)[]
        {
            ("GET /api/nodes/{id}", HttpMethod.Get, $"/api/nodes/{node}", null),
            ("GET /api/nodes/{id}/children", HttpMethod.Get, $"/api/nodes/{node}/children", null),
            ("GET /api/nodes/{id}/search", HttpMethod.Get, $"/api/nodes/{node}/search?q=foto", null),
            ("POST /api/nodes/{id}/folders", HttpMethod.Post, $"/api/nodes/{node}/folders", new { name = "intruso" }),
            ("POST /api/nodes/{id}/path-lookup", HttpMethod.Post, $"/api/nodes/{node}/path-lookup", new { paths = new[] { "a.txt" } }),
            ("PATCH /api/nodes/{id}", HttpMethod.Patch, $"/api/nodes/{node}", new { name = "robado" }),
            ("DELETE /api/nodes/{id}", HttpMethod.Delete, $"/api/nodes/{node}", null),
            ("GET /api/nodes/{id}/content", HttpMethod.Get, $"/api/nodes/{node}/content", null),
            ("GET /api/nodes/{id}/thumbnail", HttpMethod.Get, $"/api/nodes/{node}/thumbnail", null),
            ("GET /api/nodes/{id}/versions", HttpMethod.Get, $"/api/nodes/{node}/versions", null),
            ("POST /api/nodes/{id}/versions/{versionId}/restore", HttpMethod.Post, $"/api/nodes/{node}/versions/{Guid.NewGuid()}/restore", null),
            ("DELETE /api/nodes/{id}/versions/{versionId}", HttpMethod.Delete, $"/api/nodes/{node}/versions/{Guid.NewGuid()}", new { confirm = true }),
            ("GET /api/nodes/{id}/versioning", HttpMethod.Get, $"/api/nodes/{node}/versioning", null),
            ("PUT /api/nodes/{id}/versioning", HttpMethod.Put, $"/api/nodes/{node}/versioning", new { enabled = true, maxVersions = 5, maxAgeDays = 30 }),
            ("DELETE /api/nodes/{id}/versioning", HttpMethod.Delete, $"/api/nodes/{node}/versioning", null),
            ("GET /api/nodes/{id}/acl", HttpMethod.Get, $"/api/nodes/{node}/acl", null),
            ("PUT /api/nodes/{id}/acl/inheritance", HttpMethod.Put, $"/api/nodes/{node}/acl/inheritance", new { inherit = false }),
            ("GET /api/nodes/{id}/permissions", HttpMethod.Get, $"/api/nodes/{node}/permissions", null),
            ("POST /api/trash/{nodeId}/restore", HttpMethod.Post, $"/api/trash/{node}/restore", null),
            ("DELETE /api/trash/{nodeId}", HttpMethod.Delete, $"/api/trash/{node}", new { confirm = true }),
        };

        var report = new List<string>();
        foreach (var (route, method, path, body) in attempts)
        {
            var response = await w.SendAsync(method, path, body, w.Marta.Bearer);
            var code = response.StatusCode == HttpStatusCode.NotFound ? await CodeAsync(response) : null;
            if (code != "node_not_found")
                report.Add($"{route} answered {(int)response.StatusCode} code {code}");
        }

        Assert.True(report.Count == 0, string.Join(Environment.NewLine, report));
        Assert.DoesNotContain(await EntriesAsync(w.Host), e => e.Action == AuthorizationAuditActions.AdminAccess);
    }

    // Escenario: el acceso de un admin asignado se audita agregado por Nodo
    [Fact]
    public async Task An_assigned_admin_reading_is_audited_per_Node_and_aggregated_in_the_window()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);
        Assert.Equal(HttpStatusCode.NoContent, (await w.SendAsync(HttpMethod.Put, $"/api/admin/admins/{w.Marta.Id}/assignments/spaces/{w.Space}", null, w.Root.Bearer)).StatusCode);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, $"/api/nodes/{w.Fotos}", null, w.Marta.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, $"/api/nodes/{w.Docs}", null, w.Marta.Bearer)).StatusCode);

        var access = (await EntriesAsync(w.Host)).Where(e => e.Action == AuthorizationAuditActions.AdminAccess).ToList();
        Assert.Equal(2, access.Count);
        var fotos = Assert.Single(access, e => e.NodeId == w.Fotos);
        var docs = Assert.Single(access, e => e.NodeId == w.Docs);
        Assert.Equal(5, fotos.RepeatCount);
        Assert.Equal(1, docs.RepeatCount);
        Assert.All(access, e => Assert.Equal((w.Marta.Id, "Succeeded"), (e.PrincipalId!.Value, e.Outcome)));
        AssertNoSensitiveData(access, w.Bearers);
    }

    // ---- normal reads ----------------------------------------------------------------------------------------------------------------

    // Escenario: las lecturas normales no se auditan
    [Fact]
    public async Task Normal_reads_by_the_owner_write_no_entry()
    {
        var w = await StartAsync();
        await using var _ = new Cleanup(w);
        var before = (await EntriesAsync(w.Host)).Select(e => e.Id).ToHashSet();

        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, $"/api/nodes/{w.Fotos}", null, w.Lucia.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, $"/api/nodes/{w.Fotos}/children", null, w.Lucia.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, "/api/me/shared", null, w.Lucia.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, $"/api/nodes/{w.Fotos}/permissions/mine", null, w.Lucia.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, "/api/acl/templates", null, w.Lucia.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.SendAsync(HttpMethod.Get, "/api/directory/principals?q=pab", null, w.Lucia.Bearer)).StatusCode);

        Assert.DoesNotContain(await EntriesAsync(w.Host), e => !before.Contains(e.Id));
    }
}
