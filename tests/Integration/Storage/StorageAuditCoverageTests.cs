using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0071 (ADR-0007, ADR-0017): the audit coverage of Storage as a whole, with the real Host and PostgreSQL. Every mutating endpoint and
/// every facade of storage.md 3.3 writes the action of the catalog of 7.2 with principal, Node and outcome; every denial writes
/// <c>storage.access.denied</c>; the superadmin in a foreign Space is audited; and no entry carries file content, local paths of the
/// Device or secrets.
/// </summary>
public sealed class StorageAuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string ContentMarker = "CONTENT-MARKER-5f3a9c-do-not-audit";

    /// <summary>Every mutating route of Storage (storage.md 9). A new one fails the canary until the sweeps below cover it.</summary>
    private static readonly string[] MutatingRoutes =
    [
        "POST /api/spaces", "PATCH /api/spaces/{id}", "PUT /api/spaces/{id}/quota", "PUT /api/spaces/{id}/owner", "PUT /api/spaces/{id}/versioning",
        "DELETE /api/spaces/{id}", "POST /api/spaces/{id}/trash/empty",
        "PUT /api/admin/users/{id}/quota", "POST /api/admin/users/{id}/spaces/reassign", "POST /api/admin/storage/maintenance/{kind}",
        "POST /api/nodes/{id}/folders", "POST /api/nodes/{id}/path-lookup", "PATCH /api/nodes/{id}", "DELETE /api/nodes/{id}",
        "POST /api/nodes/{id}/content-tickets", "POST /api/nodes/{id}/zip-tickets",
        "POST /api/nodes/{id}/versions/{versionId}/restore", "DELETE /api/nodes/{id}/versions/{versionId}",
        "PUT /api/nodes/{id}/versioning", "DELETE /api/nodes/{id}/versioning",
        "POST /api/trash/{nodeId}/restore", "DELETE /api/trash/{nodeId}",
    ];

    // The ACL routes of a Node (/api/nodes/{id}/acl/...) belong to Authorization (issue 0084) and are covered by AclHttpTests.
    private static readonly Regex StorageRoute = new(@"^/api/(spaces|nodes|trash|admin/storage|admin/users/\{id\}/(quota|spaces))(/|$)(?!.*/acl(/|$))", RegexOptions.Compiled);

    private sealed record Person(Guid Id, string Bearer);

    private sealed class World
    {
        public required OidcTestHost Host { get; init; }
        public required Person Root { get; init; }
        public required Person Lucia { get; init; }
        public required Person Pablo { get; init; }
        public required Person Mallory { get; init; }
        public required Person Otto { get; init; }
        public Guid Space { get; set; }
        public Guid SpaceRoot { get; set; }
        public List<string> Bearers => [Root.Bearer, Lucia.Bearer, Pablo.Bearer, Mallory.Bearer, Otto.Bearer];
    }

    private async Task<World> StartAsync()
    {
        var database = $"auditcov_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        async Task<Person> Seed(string name, IdentityRole role)
        {
            var id = (await SeedUserAsync(host, name, role)).Value;
            return new Person(id, await LoginAsync(host, name));
        }
        return new World
        {
            Host = host, Root = await Seed("root", IdentityRole.Superadmin), Lucia = await Seed("lucia", IdentityRole.User),
            Pablo = await Seed("pablo", IdentityRole.User), Mallory = await Seed("mallory", IdentityRole.User), Otto = await Seed("otto", IdentityRole.User),
        };
    }

    private static CurrentPrincipal AsUser(Guid user) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);

    private sealed record Entry(Guid Id, string PrincipalType, Guid? PrincipalId, string Action, Guid? NodeId, string Outcome, JsonElement Data, string Raw, int RepeatCount = 1);

    private static async Task<List<Entry>> EntriesAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return rows.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
            return new Entry(e.Id, e.PrincipalType, e.PrincipalId, e.Action, e.NodeId, json.GetProperty("outcome").GetString()!,
                json.TryGetProperty("data", out var data) ? data : default, e.DetailsJson, e.RepeatCount);
        }).ToList();
    }

    private static async Task<Guid> CreateAsync(World w, string name, Guid owner)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, w.Root.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Space, Guid Root)> CreateWithRootAsync(World w, string name, Guid owner)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, w.Root.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    private static async Task<CommitVersionResult> CommitAsync(World w, Guid parent, string name, string text, DateTimeOffset mtime, Guid user)
    {
        var content = Encoding.UTF8.GetBytes(text);
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        Assert.True(await ingestion.StoreBlobAsync(hash, new MemoryStream(content), content.Length, default) is BlobStoreResult.Stored or BlobStoreResult.AlreadyPresent);
        return await ingestion.CommitVersionAsync(AsUser(user), new CommitVersionRequest(parent, name, hash, content.Length, mtime, null), default);
    }

    private static async Task<Guid> NewFileAsync(World w, Guid parent, string name, int versions, Guid user)
    {
        Guid node = default;
        for (var i = 0; i < versions; i++)
            node = Assert.IsAssignableFrom<CommitVersionResult>(await CommitAsync(w, parent, name, $"{ContentMarker} {name} v{i}", new DateTimeOffset(2026, 12, 1, 8 + i, 0, 0, TimeSpan.Zero), user)) switch
            {
                CommitVersionResult.Created c => c.NodeId,
                var other => throw new InvalidOperationException("Commit did not create a Version: " + other),
            };
        return node;
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name, Person who)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, who.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Current, Guid Old)> VersionsOfAsync(World w, Guid file, Person who)
    {
        var rows = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{file}/versions", null, who.Bearer))).EnumerateArray().ToList();
        return (rows.Single(v => v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid(), rows.First(v => !v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid());
    }

    private static string Normalize(string pattern) => Regex.Replace(pattern, @"\{(\w+):[^}]+\}", "{$1}");

    private static HashSet<string> ActualMutatingRoutes(OidcTestHost host) =>
        host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Where(m => m is "POST" or "PUT" or "PATCH" or "DELETE")
                .Select(m => (Method: m, Path: Normalize(e.RoutePattern.RawText!))))
            .Where(r => StorageRoute.IsMatch(r.Path)).Select(r => $"{r.Method} {r.Path}").ToHashSet();

    /// <summary>No entry may carry file content, a local path of the Device or a secret (storage.md 7.2, arquitectura 4).</summary>
    private static void AssertNoSensitiveData(IEnumerable<Entry> entries, IEnumerable<string> secrets)
    {
        var forbidden = new List<string> { ContentMarker, Password, "Bearer ", "client_secret", "refresh_token", "password" };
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

    // Escenario: la lista de endpoints mutadores de storage.md 9 es la que recorre el test
    [Fact]
    public async Task The_mutating_routes_of_Storage_are_exactly_the_ones_the_sweeps_cover()
    {
        var w = await StartAsync();
        await using var _ = w.Host;

        var actual = ActualMutatingRoutes(w.Host);

        Assert.Equal(MutatingRoutes.Order().ToList(), actual.Order().ToList());
    }

    // ---- every mutation ----------------------------------------------------------------------------------------------------------

    // Escenario: cada mutación se audita
    [Fact]
    public async Task Every_successful_mutation_writes_exactly_its_catalog_action_with_principal_Node_and_outcome()
    {
        var w = await StartAsync();
        await using var _ = w.Host;
        var covered = new HashSet<string>();
        var seen = new HashSet<Guid>();

        // Runs one operation and checks the entries it adds: the expected actions and no others, once each, all Succeeded, by the principal.
        async Task Step(string route, Func<Task<HttpStatusCode>> run, HttpStatusCode status, Guid? principal, Guid? node, params string[] expected)
        {
            covered.Add(route);
            var before = (await EntriesAsync(w.Host)).Select(e => e.Id).ToHashSet();
            Assert.Equal(status, await run());
            var added = (await EntriesAsync(w.Host)).Where(e => !before.Contains(e.Id)).ToList();
            // The entries of other modules (the deactivation of a user is audited by Identity) are not Storage's.
            added = added.Where(e => !e.Action.StartsWith("identity.", StringComparison.Ordinal)).ToList();
            // ADR-0007: the superadmin acting in a Space that is not hers is always audited, besides the entry of the mutation.
            if (principal == w.Root.Id && !expected.Contains(StorageAuditActions.SuperadminAccess))
            {
                var access = added.Where(e => e.Action == StorageAuditActions.SuperadminAccess).ToList();
                Assert.True(access.Count <= 1, "More than one superadmin access entry for one operation");
                added = added.Where(e => e.Action != StorageAuditActions.SuperadminAccess).ToList();
                foreach (var a in access)
                    Assert.Equal(("User", (Guid?)w.Root.Id, "Succeeded"), (a.PrincipalType, a.PrincipalId, a.Outcome));
            }
            Assert.Equal(expected.Order().ToList(), added.Select(e => e.Action).Order().ToList());
            foreach (var entry in added)
            {
                Assert.Equal("Succeeded", entry.Outcome);
                if (principal is { } p)
                    Assert.Equal(("User", (Guid?)p), (entry.PrincipalType, entry.PrincipalId));
                else
                    Assert.Equal("System", entry.PrincipalType);
            }
            if (node is { } n)
                Assert.Equal(n, added.First(e => e.Action == expected[0]).NodeId);
            foreach (var entry in added)
                seen.Add(entry.Id);
        }

        Task<HttpStatusCode> Send(HttpMethod method, string path, object? body, Person who) =>
            SendAsync(w.Host, method, path, body, who.Bearer).ContinueWith(t => t.Result.StatusCode);

        // Spaces
        Guid familia = default, familiaRoot = default;
        await Step("POST /api/spaces", async () =>
        {
            var r = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name = "Familia", ownerUserId = w.Lucia.Id }, w.Root.Bearer);
            var body = await JsonAsync(r);
            (familia, familiaRoot) = (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
            return r.StatusCode;
        }, HttpStatusCode.Created, w.Root.Id, null, StorageAuditActions.SpaceCreated);
        w.Space = familia;
        w.SpaceRoot = familiaRoot;
        await Step("PATCH /api/spaces/{id}", () => Send(HttpMethod.Patch, $"/api/spaces/{familia}", new { name = "Familia 2" }, w.Root),
            HttpStatusCode.NoContent, w.Root.Id, null, StorageAuditActions.SpaceUpdated);
        await Step("PUT /api/spaces/{id}/quota", () => Send(HttpMethod.Put, $"/api/spaces/{familia}/quota", new { quotaBytes = 10_000_000L }, w.Root),
            HttpStatusCode.NoContent, w.Root.Id, null, StorageAuditActions.QuotaChanged);
        await Step("PUT /api/admin/users/{id}/quota", () => Send(HttpMethod.Put, $"/api/admin/users/{w.Lucia.Id}/quota", new { quotaBytes = 20_000_000L }, w.Root),
            HttpStatusCode.NoContent, w.Root.Id, null, StorageAuditActions.QuotaChanged);
        await Step("PUT /api/spaces/{id}/versioning", () => Send(HttpMethod.Put, $"/api/spaces/{familia}/versioning", new { enabled = true, maxVersions = 20, maxAgeDays = 100 }, w.Root),
            HttpStatusCode.NoContent, w.Root.Id, null, StorageAuditActions.SpaceVersioningChanged);
        var cambio = Guid.Empty;
        await Step("POST /api/spaces", async () =>
        {
            cambio = await CreateAsync(w, "Cambio", w.Lucia.Id);
            return HttpStatusCode.Created;
        }, HttpStatusCode.Created, w.Root.Id, null, StorageAuditActions.SpaceCreated);
        await Step("PUT /api/spaces/{id}/owner", () => Send(HttpMethod.Put, $"/api/spaces/{cambio}/owner", new { ownerUserId = w.Pablo.Id }, w.Root),
            HttpStatusCode.NoContent, w.Root.Id, null, StorageAuditActions.SpaceOwnerChanged);

        // Tree: folders, facades, rename, move
        Guid docs = default;
        await Step("POST /api/nodes/{id}/folders", async () =>
        {
            var r = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{familiaRoot}/folders", new { name = "docs" }, w.Lucia.Bearer);
            docs = (await JsonAsync(r)).GetProperty("id").GetGuid();
            return r.StatusCode;
        }, HttpStatusCode.Created, w.Lucia.Id, null, StorageAuditActions.NodeCreated);
        Guid fotos = default;
        await Step("IStorageIngestion.EnsureFolderPathAsync", async () =>
        {
            await using var scope = w.Host.Factory.Services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<IStorageIngestion>().EnsureFolderPathAsync(AsUser(w.Lucia.Id), familiaRoot, "fotos/2026", default);
            fotos = Assert.IsType<FolderResult.Ok>(result).FolderNodeId;
            return HttpStatusCode.OK;
        }, HttpStatusCode.OK, w.Lucia.Id, null, StorageAuditActions.NodeCreated, StorageAuditActions.NodeCreated);
        Guid file = default;
        await Step("IStorageIngestion.CommitVersionAsync", async () =>
        {
            file = await NewFileAsync(w, familiaRoot, "nota.txt", 1, w.Lucia.Id);
            return HttpStatusCode.OK;
        }, HttpStatusCode.OK, w.Lucia.Id, null, StorageAuditActions.VersionCreated);
        Assert.True((await EntriesAsync(w.Host)).Last(e => e.Action == StorageAuditActions.VersionCreated).Data.GetProperty("fileCreated").GetString() is "True" or "true");
        await Step("IStorageIngestion.CommitVersionAsync", async () =>
        {
            Assert.IsType<CommitVersionResult.Created>(await CommitAsync(w, familiaRoot, "nota.txt", $"{ContentMarker} segunda", new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero), w.Lucia.Id));
            return HttpStatusCode.OK;
        }, HttpStatusCode.OK, w.Lucia.Id, file, StorageAuditActions.VersionCreated);
        await Step("PATCH /api/nodes/{id}", () => Send(HttpMethod.Patch, $"/api/nodes/{file}", new { name = "nota2.txt" }, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, file, StorageAuditActions.NodeRenamed);
        await Step("PATCH /api/nodes/{id}", () => Send(HttpMethod.Patch, $"/api/nodes/{file}", new { parentId = docs }, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, file, StorageAuditActions.NodeMoved);

        // Versioning overrides
        await Step("PUT /api/nodes/{id}/versioning", () => Send(HttpMethod.Put, $"/api/nodes/{docs}/versioning", new { enabled = true, maxVersions = 5, maxAgeDays = 30, confirm = true }, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, docs, StorageAuditActions.VersioningOverrideSet);
        await Step("DELETE /api/nodes/{id}/versioning", () => Send(HttpMethod.Delete, $"/api/nodes/{docs}/versioning", null, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, docs, StorageAuditActions.VersioningOverrideRemoved);

        // Versions
        var (current, old) = await VersionsOfAsync(w, file, w.Lucia);
        // A content ticket has no entry of its own in the catalog (storage.md 7.2): issuing it mutates nothing that is stored.
        await Step("POST /api/nodes/{id}/content-tickets", () => Send(HttpMethod.Post, $"/api/nodes/{file}/content-tickets", new { disposition = "attachment" }, w.Lucia),
            HttpStatusCode.Created, w.Lucia.Id, null);
        await Step("POST /api/nodes/{id}/path-lookup", () => Send(HttpMethod.Post, $"/api/nodes/{docs}/path-lookup", new { paths = new[] { "a.txt" } }, w.Lucia),
            HttpStatusCode.OK, w.Lucia.Id, null);
        await Step("POST /api/nodes/{id}/zip-tickets", () => Send(HttpMethod.Post, $"/api/nodes/{docs}/zip-tickets", null, w.Lucia),
            HttpStatusCode.Created, w.Lucia.Id, docs, StorageAuditActions.ZipPrepared);
        await Step("POST /api/nodes/{id}/versions/{versionId}/restore", () => Send(HttpMethod.Post, $"/api/nodes/{file}/versions/{old}/restore", null, w.Lucia),
            HttpStatusCode.Created, w.Lucia.Id, file, StorageAuditActions.VersionRestored);
        await Step("DELETE /api/nodes/{id}/versions/{versionId}", () => Send(HttpMethod.Delete, $"/api/nodes/{file}/versions/{current}", new { confirm = true }, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, file, StorageAuditActions.VersionDeleted);

        // Trash
        await Step("DELETE /api/nodes/{id}", () => Send(HttpMethod.Delete, $"/api/nodes/{file}", null, w.Lucia),
            HttpStatusCode.OK, w.Lucia.Id, file, StorageAuditActions.NodeTrashed);
        await Step("POST /api/trash/{nodeId}/restore", () => Send(HttpMethod.Post, $"/api/trash/{file}/restore", null, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, file, StorageAuditActions.NodeRestored);
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Delete, $"/api/nodes/{file}", null, w.Lucia));
        await Step("DELETE /api/trash/{nodeId}", () => Send(HttpMethod.Delete, $"/api/trash/{file}", new { confirm = true }, w.Lucia),
            HttpStatusCode.NoContent, w.Lucia.Id, null, StorageAuditActions.NodePurged);
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Delete, $"/api/nodes/{fotos}", null, w.Lucia));
        await Step("POST /api/spaces/{id}/trash/empty", () => Send(HttpMethod.Post, $"/api/spaces/{familia}/trash/empty", new { confirm = true }, w.Lucia),
            HttpStatusCode.OK, w.Lucia.Id, null, StorageAuditActions.TrashEmptied);

        // Deleting a Space, in two steps (request by the user, completion by the system)
        var efimero = await CreateAsync(w, "Efimero", w.Lucia.Id);
        await Step("DELETE /api/spaces/{id}", () => Send(HttpMethod.Delete, $"/api/spaces/{efimero}", new { confirmName = "Efimero" }, w.Root),
            HttpStatusCode.Accepted, w.Root.Id, null, StorageAuditActions.SpaceDeleted);
        await Step("SpaceDeletion.ProcessAsync", async () =>
        {
            await using var scope = w.Host.Factory.Services.CreateAsyncScope();
            Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<SpaceDeletion>().ProcessAsync(default)).SpacesCompleted);
            return HttpStatusCode.OK;
        }, HttpStatusCode.OK, null, null, StorageAuditActions.SpaceDeletionCompleted);

        // Deactivation (an event of Identity) and reassignment
        await CreateAsync(w, "Viajes", w.Otto.Id);
        await Step("UserDeactivated handler", () => Send(HttpMethod.Post, $"/api/admin/users/{w.Otto.Id}/deactivate", null, w.Root),
            HttpStatusCode.NoContent, null, null, StorageAuditActions.SpaceOwnerInactive);
        await Step("POST /api/admin/users/{id}/spaces/reassign", () => Send(HttpMethod.Post, $"/api/admin/users/{w.Otto.Id}/spaces/reassign", new { toUserId = w.Pablo.Id }, w.Root),
            HttpStatusCode.OK, w.Root.Id, null, StorageAuditActions.UserSpacesReassigned);

        // Maintenance
        await Step("POST /api/admin/storage/maintenance/{kind}", async () =>
        {
            var response = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/storage/maintenance/retention", null, w.Root.Bearer);
            var runId = (await JsonAsync(response)).GetProperty("runId").GetGuid();
            for (var i = 0; i < 100; i++)
            {
                var run = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/admin/storage/maintenance?kind=retention", null, w.Root.Bearer)))
                    .EnumerateArray().FirstOrDefault(r => r.GetProperty("id").GetGuid() == runId);
                if (run.ValueKind == JsonValueKind.Object && run.GetProperty("status").GetString() != "Running")
                    break;
                await Task.Delay(100);
            }
            return response.StatusCode;
        }, HttpStatusCode.Accepted, w.Root.Id, null, StorageAuditActions.MaintenanceTriggered);

        // Every mutating route was covered by a step, with a single entry per mutation (no duplicates of the same action for one step).
        foreach (var route in MutatingRoutes)
            Assert.Contains(route, covered);
        AssertNoSensitiveData((await EntriesAsync(w.Host)).Where(e => seen.Contains(e.Id)), w.Bearers);
    }

    // ---- every denial ----------------------------------------------------------------------------------------------------------

    // Escenario: cada denegación se audita
    [Fact]
    public async Task Every_protected_endpoint_denies_a_principal_without_permission_and_audits_storage_access_denied()
    {
        var w = await StartAsync();
        await using var _ = w.Host;
        var (familia, familiaRoot) = await CreateWithRootAsync(w, "Familia", w.Lucia.Id);
        var docs = await FolderAsync(w, familiaRoot, "docs", w.Lucia);
        var file = await NewFileAsync(w, docs, "nota.txt", 2, w.Lucia.Id);
        var (current, old) = await VersionsOfAsync(w, file, w.Lucia);
        var trashed = await NewFileAsync(w, docs, "vieja.txt", 1, w.Lucia.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{trashed}", null, w.Lucia.Bearer)).StatusCode);

        var attempts = new (string Route, HttpMethod Method, string Path, object? Body)[]
        {
            ("POST /api/spaces", HttpMethod.Post, "/api/spaces", new { name = "Mía", ownerUserId = w.Mallory.Id }),
            ("PATCH /api/spaces/{id}", HttpMethod.Patch, $"/api/spaces/{familia}", new { name = "Robado" }),
            ("PUT /api/spaces/{id}/quota", HttpMethod.Put, $"/api/spaces/{familia}/quota", new { quotaBytes = 1L }),
            ("PUT /api/spaces/{id}/owner", HttpMethod.Put, $"/api/spaces/{familia}/owner", new { ownerUserId = w.Mallory.Id }),
            ("PUT /api/spaces/{id}/versioning", HttpMethod.Put, $"/api/spaces/{familia}/versioning", new { enabled = true, maxVersions = 20, maxAgeDays = 100 }),
            ("DELETE /api/spaces/{id}", HttpMethod.Delete, $"/api/spaces/{familia}", new { confirmName = "Familia" }),
            ("POST /api/spaces/{id}/trash/empty", HttpMethod.Post, $"/api/spaces/{familia}/trash/empty", new { confirm = true }),
            ("PUT /api/admin/users/{id}/quota", HttpMethod.Put, $"/api/admin/users/{w.Lucia.Id}/quota", new { quotaBytes = 1L }),
            ("POST /api/admin/users/{id}/spaces/reassign", HttpMethod.Post, $"/api/admin/users/{w.Otto.Id}/spaces/reassign", new { toUserId = w.Mallory.Id }),
            ("POST /api/admin/storage/maintenance/{kind}", HttpMethod.Post, "/api/admin/storage/maintenance/retention", null),
            ("POST /api/nodes/{id}/folders", HttpMethod.Post, $"/api/nodes/{docs}/folders", new { name = "intruso" }),
            ("POST /api/nodes/{id}/path-lookup", HttpMethod.Post, $"/api/nodes/{docs}/path-lookup", new { paths = new[] { "a.txt" } }),
            ("POST /api/nodes/{id}/content-tickets", HttpMethod.Post, $"/api/nodes/{file}/content-tickets", new { disposition = "inline" }),
            ("POST /api/nodes/{id}/zip-tickets", HttpMethod.Post, $"/api/nodes/{docs}/zip-tickets", null),
            ("PATCH /api/nodes/{id}", HttpMethod.Patch, $"/api/nodes/{file}", new { name = "robado.txt" }),
            ("DELETE /api/nodes/{id}", HttpMethod.Delete, $"/api/nodes/{file}", null),
            ("POST /api/nodes/{id}/versions/{versionId}/restore", HttpMethod.Post, $"/api/nodes/{file}/versions/{old}/restore", null),
            ("DELETE /api/nodes/{id}/versions/{versionId}", HttpMethod.Delete, $"/api/nodes/{file}/versions/{old}", new { confirm = true }),
            ("PUT /api/nodes/{id}/versioning", HttpMethod.Put, $"/api/nodes/{docs}/versioning", new { enabled = true, maxVersions = 5, maxAgeDays = 30 }),
            ("DELETE /api/nodes/{id}/versioning", HttpMethod.Delete, $"/api/nodes/{docs}/versioning", null),
            ("POST /api/trash/{nodeId}/restore", HttpMethod.Post, $"/api/trash/{trashed}/restore", null),
            ("DELETE /api/trash/{nodeId}", HttpMethod.Delete, $"/api/trash/{trashed}", new { confirm = true }),
        };
        Assert.Equal(MutatingRoutes.Order().ToList(), attempts.Select(a => a.Route).Order().ToList());
        Assert.NotEqual(current, old);

        // Issue 0089: repeated denials of the same principal on the same Node inside the window are one entry with RepeatCount (authorization.md 8.3),
        // so an attempt either adds an entry or raises the counter of an existing one; the action it attempted is kept only by the first of a run.
        var report = new List<string>();
        var aggregated = new List<string>();
        foreach (var (route, method, path, body) in attempts)
        {
            var beforeEntries = await EntriesAsync(w.Host);
            var before = beforeEntries.Select(e => e.Id).ToHashSet();
            var beforeRepeats = beforeEntries.Where(e => e.Action == StorageAuditActions.AccessDenied).Sum(e => e.RepeatCount);

            var response = await SendAsync(w.Host, method, path, body, w.Mallory.Bearer);

            // Mallory cannot read any Node of the Space: the routes of a Node (and trash/empty) answer as for an unknown id (Q90).
            var hidden = path.StartsWith("/api/nodes/", StringComparison.Ordinal) || path.StartsWith("/api/trash/", StringComparison.Ordinal)
                || path.EndsWith("/trash/empty", StringComparison.Ordinal);
            Assert.True(response.StatusCode == (hidden ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden), $"{route} answered {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            var afterEntries = await EntriesAsync(w.Host);
            Assert.Equal(beforeRepeats + 1, afterEntries.Where(e => e.Action == StorageAuditActions.AccessDenied).Sum(e => e.RepeatCount));
            var added = afterEntries.Where(e => !before.Contains(e.Id)).ToList();
            if (added.All(e => e.Action != StorageAuditActions.AccessDenied))
            {
                aggregated.Add(route);
                Assert.DoesNotContain(added, e => e.Outcome == "Succeeded");
                continue;
            }
            var denied = Assert.Single(added, e => e.Action == StorageAuditActions.AccessDenied);
            Assert.Equal(("User", (Guid?)w.Mallory.Id, "Denied"), (denied.PrincipalType, denied.PrincipalId, denied.Outcome));
            var attempted = denied.Data.TryGetProperty("action", out var a) ? a.GetString() : denied.Data.TryGetProperty("operation", out var o) ? o.GetString() : null;
            Assert.False(string.IsNullOrEmpty(attempted), $"{route}: the denial does not say which action was attempted: {denied.Raw}");
            Assert.DoesNotContain(added, e => e.Outcome == "Succeeded");
            report.Add($"{route} => {attempted}");
        }

        Assert.Equal(attempts.Length, (await EntriesAsync(w.Host)).Where(e => e.Action == StorageAuditActions.AccessDenied).Sum(e => e.RepeatCount));
        AssertNoSensitiveData((await EntriesAsync(w.Host)).Where(e => e.Action == StorageAuditActions.AccessDenied), w.Bearers);
        Assert.Equal(ExpectedAttemptedActions.Where(e => !aggregated.Contains(e[..e.IndexOf(" => ", StringComparison.Ordinal)])).ToList(), report);
        Assert.True(aggregated.Count > 0, "the attempts on the same Node should have been aggregated");
    }

    /// <summary>The action each denial records as attempted: the permission of the Node, or the operation of the Space and administration use cases.</summary>
    private static readonly string[] ExpectedAttemptedActions =
    [
        "POST /api/spaces => create", "PATCH /api/spaces/{id} => admin", "PUT /api/spaces/{id}/quota => quota", "PUT /api/spaces/{id}/owner => owner",
        "PUT /api/spaces/{id}/versioning => admin", "DELETE /api/spaces/{id} => delete", "POST /api/spaces/{id}/trash/empty => admin",
        "PUT /api/admin/users/{id}/quota => user_quota", "POST /api/admin/users/{id}/spaces/reassign => reassign",
        "POST /api/admin/storage/maintenance/{kind} => maintenance.run", "POST /api/nodes/{id}/folders => write", "POST /api/nodes/{id}/path-lookup => write", "POST /api/nodes/{id}/content-tickets => read", "POST /api/nodes/{id}/zip-tickets => read", "PATCH /api/nodes/{id} => move",
        "DELETE /api/nodes/{id} => delete", "POST /api/nodes/{id}/versions/{versionId}/restore => restore", "DELETE /api/nodes/{id}/versions/{versionId} => delete",
        "PUT /api/nodes/{id}/versioning => admin", "DELETE /api/nodes/{id}/versioning => admin", "POST /api/trash/{nodeId}/restore => restore",
        "DELETE /api/trash/{nodeId} => delete",
    ];

    // ---- the superadmin in a foreign Space --------------------------------------------------------------------------------------

    // Escenario: superadmin en Espacio ajeno
    [Fact]
    public async Task The_superadmin_downloading_a_file_of_a_foreign_Space_leaves_a_storage_superadmin_access_entry()
    {
        var w = await StartAsync();
        await using var _ = w.Host;
        var (_, familiaRoot) = await CreateWithRootAsync(w, "Lucía", w.Lucia.Id);
        var file = await NewFileAsync(w, familiaRoot, "nota.txt", 1, w.Lucia.Id);
        var before = (await EntriesAsync(w.Host)).Select(e => e.Id).ToHashSet();

        var download = await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{file}/content", null, w.Root.Bearer);

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        var added = (await EntriesAsync(w.Host)).Where(e => !before.Contains(e.Id)).ToList();
        var entry = Assert.Single(added);
        Assert.Equal((StorageAuditActions.SuperadminAccess, "User", (Guid?)w.Root.Id, (Guid?)file, "Succeeded"), (entry.Action, entry.PrincipalType, entry.PrincipalId, entry.NodeId, entry.Outcome));
        Assert.Equal("read", entry.Data.GetProperty("action").GetString());

        // The owner reading her own file leaves nothing, so the entry above is not noise.
        var ownRead = await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{file}/content", null, w.Lucia.Bearer);
        Assert.Equal(HttpStatusCode.OK, ownRead.StatusCode);
        Assert.Equal(before.Count + 1, (await EntriesAsync(w.Host)).Count);
        AssertNoSensitiveData(added, w.Bearers);
    }

    // ---- the detector of sensitive data detects ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("{\"outcome\":\"Succeeded\",\"data\":{\"note\":\"CONTENT-MARKER-5f3a9c-do-not-audit\"}}")]
    [InlineData("{\"outcome\":\"Succeeded\",\"data\":{\"path\":\"/storage/emulated/0/DCIM/a.jpg\"}}")]
    [InlineData("{\"outcome\":\"Succeeded\",\"data\":{\"path\":\"C:\\\\Users\\\\lucia\\\\a.jpg\"}}")]
    [InlineData("{\"outcome\":\"Succeeded\",\"data\":{\"auth\":\"Bearer abc\"}}")]
    public void The_sensitive_data_check_fails_on_content_local_paths_and_secrets(string raw)
    {
        var entry = new Entry(Guid.NewGuid(), "User", Guid.NewGuid(), "storage.node.created", null, "Succeeded", default, raw);

        Assert.ThrowsAny<Exception>(() => AssertNoSensitiveData([entry], []));
    }
}
