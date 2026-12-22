using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0145: <c>POST /api/nodes/{id}/path-lookup</c> through HTTP with the real ACL (storage.md 12.6, decision D2).</summary>
public sealed class PathLookupHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaBearer { get; init; }
        public required Guid Pablo { get; init; }
        public required string PabloBearer { get; init; }
        public required string MalloryBearer { get; init; }
        public Guid Docs { get; set; }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static readonly DateTimeOffset Mtime = new(2026, 3, 1, 8, 30, 0, TimeSpan.Zero);

    /// <summary>A "Docs" folder of lucia in which pablo has the given permissions.</summary>
    private Task<World> StartAsync(params string[] pablo) => StartAsync(new Dictionary<string, string>(), pablo);

    private async Task<World> StartAsync(Dictionary<string, string> extraSettings, params string[] pablo)
    {
        var database = $"pathlookup_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string>(extraSettings) { ["Identity:RateLimitPerMinute"] = "1000" });
        var lucia = (await SeedUserAsync(host, "lucia", DeviceCloud.Identity.Domain.GlobalRole.User)).Value;
        var pabloId = (await SeedUserAsync(host, "pablo", DeviceCloud.Identity.Domain.GlobalRole.User)).Value;
        await SeedUserAsync(host, "mallory", DeviceCloud.Identity.Domain.GlobalRole.User);
        var w = new World
        {
            Host = host, Lucia = lucia, LuciaBearer = await LoginAsync(host, "lucia"), Pablo = pabloId,
            PabloBearer = await LoginAsync(host, "pablo"), MalloryBearer = await LoginAsync(host, "mallory"),
        };
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var root = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value;
            w.Docs = await FolderAsync(w, root, "Docs");
        }
        if (pablo.Length > 0) await AclAsync(w, w.Docs, pablo, []);
        return w;
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.LuciaBearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> FileAsync(World w, Guid parent, string name, string content)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<IStorageIngestion>();
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await ingestion.StoreBlobAsync(hash, new MemoryStream(bytes), bytes.Length, default);
        var principal = new CurrentPrincipal(PrincipalType.User, w.Lucia, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Pwa);
        return Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal,
            new CommitVersionRequest(parent, name, hash, bytes.Length, Mtime, null), default)).NodeId;
    }

    private static async Task AclAsync(World w, Guid node, string[] allow, string[] deny)
    {
        var response = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{w.Pablo}", new { allow, deny }, w.LuciaBearer);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> LookupAsync(World w, Guid node, object body, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{node}/path-lookup", body, bearer ?? w.PabloBearer);

    private static async Task<JsonElement[]> ResultsAsync(World w, Guid node, params string[] paths)
    {
        var response = await LookupAsync(w, node, new { paths });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var results = (await JsonAsync(response)).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(paths, results.Select(r => r.GetProperty("path").GetString()));
        return results;
    }

    private static string? Status(JsonElement result) => result.TryGetProperty("status", out var status) ? status.GetString() : null;

    private static string[] Properties(JsonElement result) => result.EnumerateObject().Select(p => p.Name).Order().ToArray();

    // Escenario: path-lookup
    [Fact]
    public async Task Each_path_answers_its_status_and_only_readable_Nodes_give_data()
    {
        await using var w = await StartAsync("read", "write");
        var a = await FileAsync(w, w.Docs, "a.txt", "hello");
        var fotos = await FolderAsync(w, w.Docs, "fotos");
        await FileAsync(w, w.Docs, "b", "a file");
        var secret = await FileAsync(w, w.Docs, "secreto.txt", "top");
        await AclAsync(w, secret, [], ["read"]);

        var results = await ResultsAsync(w, w.Docs, "a.txt", "fotos", "b/c.txt", "nuevo.txt", "secreto.txt", "A.TXT", "a.txt", "no/existe");

        Assert.Equal(["file", "folder", "blocked", "missing", "exists_hidden", "file", "file", "missing"], results.Select(Status));
        Assert.Equal(a, results[0].GetProperty("nodeId").GetGuid());
        Assert.Equal(5, results[0].GetProperty("size").GetInt64());
        Assert.Equal(Mtime, results[0].GetProperty("sourceMTime").GetDateTimeOffset());
        Assert.Equal(["nodeId", "path", "status"], Properties(results[1]));
        Assert.Equal(fotos, results[1].GetProperty("nodeId").GetGuid());
        Assert.Equal(["path", "status"], Properties(results[3]));
        Assert.Equal(["path", "status"], Properties(results[4]));
    }

    // Escenario: path-lookup se corta en el primer segmento sin read
    [Fact]
    public async Task The_walk_stops_at_the_first_segment_without_read()
    {
        await using var w = await StartAsync("read", "write");
        var hidden = await FolderAsync(w, w.Docs, "privado");
        await FileAsync(w, hidden, "plan.txt", "plan");
        await AclAsync(w, hidden, [], ["read"]);

        var results = await ResultsAsync(w, w.Docs, "privado/plan.txt", "privado/otro/x.txt", "privado");

        Assert.All(results, r => Assert.Equal(("exists_hidden", "path,status"), (Status(r), string.Join(',', Properties(r)))));
    }

    // Escenario: path-lookup exige write en las carpetas intermedias
    [Fact]
    public async Task An_existing_intermediate_folder_without_write_answers_exists_hidden()
    {
        await using var w = await StartAsync("read", "write");
        var fotos = await FolderAsync(w, w.Docs, "fotos");
        await FileAsync(w, fotos, "a.jpg", "a");
        await AclAsync(w, fotos, ["read"], ["write"]);

        var results = await ResultsAsync(w, w.Docs, "fotos/a.jpg", "fotos/b.jpg", "fotos");

        Assert.Equal(["exists_hidden", "exists_hidden", "folder"], results.Select(Status));
        Assert.Equal(["path", "status"], Properties(results[0]));
    }

    [Fact]
    public async Task An_invalid_path_is_an_error_of_its_entry_only()
    {
        await using var w = await StartAsync("read", "write");

        var results = await ResultsAsync(w, w.Docs, "", "a//b", "../x", "/a", "a/", "ok.txt");

        Assert.All(results[..5], r => Assert.Equal("invalid_path", r.GetProperty("error").GetString()));
        Assert.Equal("missing", Status(results[5]));
    }

    [Fact]
    public async Task A_path_with_more_segments_than_MaxNodeDepth_is_invalid_path()
    {
        await using var w = await StartAsync(new Dictionary<string, string> { ["Storage:MaxNodeDepth"] = "16" }, "read", "write");
        static string Path(int segments) => string.Join('/', Enumerable.Repeat("a", segments));

        var results = await ResultsAsync(w, w.Docs, Path(16), Path(17), Path(100_000), "ok.txt");

        Assert.Equal(["missing", null, null, "missing"], results.Select(Status));
        Assert.All(results[1..3], r => Assert.Equal("invalid_path", r.GetProperty("error").GetString()));
    }

    // Escenario: path-lookup sin write
    [Fact]
    public async Task Without_write_on_the_base_it_is_403_node_action_denied_and_audited()
    {
        await using var w = await StartAsync("read");

        var response = await LookupAsync(w, w.Docs, new { paths = new[] { "a.txt" } });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("node_action_denied", (await JsonAsync(response)).GetProperty("code").GetString());
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.access.denied").ToListAsync();
        var entry = Assert.Single(entries);
        Assert.Equal(w.Docs, entry.NodeId);
    }

    [Fact]
    public async Task Without_access_it_is_404_and_a_bad_request_is_400()
    {
        await using var w = await StartAsync("read", "write");
        var file = await FileAsync(w, w.Docs, "a.txt", "x");

        var stranger = await LookupAsync(w, w.Docs, new { paths = new[] { "a.txt" } }, w.MalloryBearer);
        var tooMany = await LookupAsync(w, w.Docs, new { paths = Enumerable.Repeat("a.txt", 1001) });
        var noPaths = await LookupAsync(w, w.Docs, new { });
        var nullPath = await LookupAsync(w, w.Docs, new { paths = new string?[] { null } });
        var onFile = await LookupAsync(w, file, new { paths = new[] { "a" } });
        var limit = await LookupAsync(w, w.Docs, new { paths = Enumerable.Repeat("a.txt", 1000) });

        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (tooMany.StatusCode, (await JsonAsync(tooMany)).GetProperty("code").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (noPaths.StatusCode, (await JsonAsync(noPaths)).GetProperty("code").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), (nullPath.StatusCode, (await JsonAsync(nullPath)).GetProperty("code").GetString()));
        Assert.Equal("not_a_folder", (await JsonAsync(onFile)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, limit.StatusCode);
    }
}
