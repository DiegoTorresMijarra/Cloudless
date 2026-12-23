using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application;
using DeviceCloud.Storage.Application.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using static DeviceCloud.Integration.Tests.Storage.ContentTicketEndpointsTests;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0175 (storage.md 12.2): a Node without <c>read</c> does not leak that it exists. A real file with content, thumbnail and two Versions
/// is asked for on every route that takes the id of a Node, and the answer is compared, headers included, with the one for an unknown id.
/// </summary>
public sealed class HiddenNodeLeakTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string HiddenFolder = "Privado";
    private const string HiddenFile = "secreto.jpg";
    private const string HiddenLooseFile = "secreto-suelto.jpg";
    private const string HiddenTrashed = "secreto-borrado.jpg";

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"leak_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record World(Lucia Lucia, string Pablo, Guid PabloId, Guid Docs, Guid Folder, Guid File, Guid Loose, Guid Version,
        Guid Shared, Guid Visible);

    private static async Task<Guid> FolderAsync(OidcTestHost host, Lucia lucia, Guid parent, string name)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, lucia.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static byte[] Jpeg(SkiaSharp.SKColor color)
    {
        using var bitmap = new SkiaSharp.SKBitmap(800, 600);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    private static Task<Guid> FileAsync(OidcTestHost host, Lucia lucia, Guid folder, string name, SkiaSharp.SKColor color) =>
        CommitAsync(host, lucia with { Root = folder }, name, Jpeg(color));

    private static async Task AceAsync(OidcTestHost host, Lucia lucia, Guid node, Guid user, string[] allow, string[] deny)
    {
        var response = await SendAsync(host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{user}", new { allow, deny }, lucia.Bearer);
        Assert.True(response.IsSuccessStatusCode, $"ACE: {response.StatusCode}");
    }

    /// <summary>
    /// Docs (pablo reads) holds: Visible (folder), visible.jpg, secreto-suelto.jpg (denied) and Privado (denied), which holds secreto.jpg and
    /// Compartido (allowed again, so that pablo has something whose ancestor he cannot see).
    /// </summary>
    private static async Task<World> SeedAsync(OidcTestHost host)
    {
        var lucia = await LuciaAsync(host);
        var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
        var docs = await FolderAsync(host, lucia, lucia.Root, "Docs");
        var visible = await FolderAsync(host, lucia, docs, "Visible");
        await FileAsync(host, lucia, docs, "visible.jpg", SkiaSharp.SKColors.Green);
        var loose = await FileAsync(host, lucia, docs, HiddenLooseFile, SkiaSharp.SKColors.Yellow);
        var folder = await FolderAsync(host, lucia, docs, HiddenFolder);
        var file = await FileAsync(host, lucia, folder, HiddenFile, SkiaSharp.SKColors.Red);
        Assert.Equal(file, await FileAsync(host, lucia, folder, HiddenFile, SkiaSharp.SKColors.Blue));
        var shared = await FolderAsync(host, lucia, folder, "Compartido");
        await FileAsync(host, lucia, shared, "compartido.jpg", SkiaSharp.SKColors.White);
        var trashed = await FileAsync(host, lucia, folder, HiddenTrashed, SkiaSharp.SKColors.Black);
        var trashedVisible = await FileAsync(host, lucia, docs, "visible-borrado.jpg", SkiaSharp.SKColors.Gray);
        foreach (var node in new[] { trashed, trashedVisible })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Delete, $"/api/nodes/{node}", null, lucia.Bearer)).StatusCode);

        await AceAsync(host, lucia, docs, pablo, ["read"], []);
        await AceAsync(host, lucia, folder, pablo, [], ["read"]);
        await AceAsync(host, lucia, loose, pablo, [], ["read"]);
        await AceAsync(host, lucia, shared, pablo, ["read"], []);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var thumbnails = scope.ServiceProvider.GetRequiredService<ProcessThumbnails>();
            for (var i = 0; i < 30 && await thumbnails.RunOnceAsync(CancellationToken.None) != ThumbnailRunOutcome.Idle; i++)
            {
            }
        }

        var versions = (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{file}/versions", null, lucia.Bearer))).EnumerateArray().ToList();
        var old = versions.Single(v => !v.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();
        return new World(lucia, await LoginAsync(host, "pablo"), pablo, docs, folder, file, loose, old, shared, visible);
    }

    private sealed record Call(string Method, string Route, string Query = "", object? Body = null, string? IfNoneMatch = null)
    {
        public string Url(Guid node, World world) => Route.Replace("{id}", node.ToString()).Replace("{versionId}", world.Version.ToString())
            .Replace("{principalType}", "user").Replace("{principalId}", world.PabloId.ToString()) + Query.Replace("{versionId}", world.Version.ToString())
            .Replace("{principalId}", world.PabloId.ToString());
    }

    /// <summary>Every route below <c>/api/nodes/{id}</c>, with a request that would succeed for the owner of the Node.</summary>
    private static List<Call> Calls() =>
    [
        new("GET", "/api/nodes/{id}"),
        new("PATCH", "/api/nodes/{id}", Body: new { name = "Otra" }),
        new("DELETE", "/api/nodes/{id}"),
        new("GET", "/api/nodes/{id}/children"),
        new("GET", "/api/nodes/{id}/search", "?q=secreto"),
        new("POST", "/api/nodes/{id}/folders", Body: new { name = "Nueva" }),
        new("POST", "/api/nodes/{id}/path-lookup", Body: new { paths = new[] { "secreto.jpg" } }),
        new("GET", "/api/nodes/{id}/content"),
        new("GET", "/api/nodes/{id}/content", "?versionId={versionId}&disposition=attachment"),
        new("GET", "/api/nodes/{id}/thumbnail", "?size=s"),
        new("GET", "/api/nodes/{id}/versions"),
        new("POST", "/api/nodes/{id}/versions/{versionId}/restore"),
        new("DELETE", "/api/nodes/{id}/versions/{versionId}", "?confirm=true"),
        new("GET", "/api/nodes/{id}/versioning"),
        new("PUT", "/api/nodes/{id}/versioning", Body: new { enabled = true, maxVersions = 3 }),
        new("DELETE", "/api/nodes/{id}/versioning", "?confirm=true"),
        new("POST", "/api/nodes/{id}/content-tickets", Body: new { disposition = "attachment" }),
        new("POST", "/api/nodes/{id}/zip-tickets"),
        new("GET", "/api/nodes/{id}/acl"),
        new("PUT", "/api/nodes/{id}/acl/entries/{principalType}/{principalId}", Body: new { allow = new[] { "read" }, deny = Array.Empty<string>() }),
        new("DELETE", "/api/nodes/{id}/acl/entries/{principalType}/{principalId}"),
        new("PUT", "/api/nodes/{id}/acl/inheritance", Body: new { inherit = false }),
        new("GET", "/api/nodes/{id}/permissions", "?principalType=user&principalId={principalId}"),
        new("GET", "/api/nodes/{id}/permissions/mine"),
    ];

    private sealed record Answer(HttpStatusCode Status, string Headers, string Body, byte[] Raw)
    {
        /// <summary>Everything the caller receives, as text, to look for names in it.</summary>
        public string All => Headers + "\n" + Encoding.UTF8.GetString(Raw);
    }

    private static async Task<Answer> AnswerAsync(OidcTestHost host, string bearer, string method, string url, object? body = null, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body is not null)
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        var response = await host.SecureClient().SendAsync(request);
        var raw = await response.Content.ReadAsByteArrayAsync();
        var headers = string.Join("\n", response.Headers.Concat(response.Content.Headers).Where(h => h.Key is not "Date")
            .Select(h => $"{h.Key}: {string.Join(",", h.Value)}").Order(StringComparer.Ordinal));
        var text = Encoding.UTF8.GetString(raw);
        if (response.Content.Headers.ContentType?.MediaType is "application/problem+json")
        {
            var problem = JsonNode.Parse(text)!.AsObject();
            problem.Remove("traceId");
            text = problem.ToJsonString();
        }
        return new Answer(response.StatusCode, headers, text, raw);
    }

    private static void AssertNoHiddenName(string what, Answer answer) =>
        Assert.False(answer.All.Contains("secreto", StringComparison.OrdinalIgnoreCase) || answer.All.Contains(HiddenFolder, StringComparison.OrdinalIgnoreCase),
            $"{what} names a hidden Node: {answer.All}");

    [Fact]
    public async Task The_sweep_covers_every_route_that_takes_the_id_of_a_Node()
    {
        await using var host = await StartAsync();
        var actual = host.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(m => $"{m} {Regex.Replace(e.RoutePattern.RawText!, @"\{(\w+):[^}]+\}", "{$1}")}"))
            .Where(r => r.Contains("/api/nodes/{", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(Calls().Select(c => $"{c.Method} {c.Route}").Distinct().Order(StringComparer.Ordinal), actual);
    }

    // Escenario: ids ajenos responden como inexistentes
    [Fact]
    public async Task Every_route_answers_a_hidden_Node_exactly_as_an_unknown_id_headers_included()
    {
        await using var host = await StartAsync();
        var world = await SeedAsync(host);

        // The hidden file is real: its owner gets content, thumbnail, Versions and tickets from it.
        var etags = new Dictionary<string, string>();
        foreach (var path in new[] { "content", "thumbnail?size=s", "versions" })
        {
            var owner = await AnswerAsync(host, world.Lucia.Bearer, "GET", $"/api/nodes/{world.File}/{path}");
            Assert.True(owner.Status == HttpStatusCode.OK, $"{path}: {owner.Status}");
            if (Regex.Match(owner.Headers, "^ETag: (.+)$", RegexOptions.Multiline) is { Success: true } etag)
                etags[path] = etag.Groups[1].Value;
        }
        Assert.Equal(2, etags.Count);
        foreach (var path in new[] { "content-tickets", "zip-tickets" })
        {
            var node = path == "zip-tickets" ? world.Folder : world.File;
            var owner = await AnswerAsync(host, world.Lucia.Bearer, "POST", $"/api/nodes/{node}/{path}", path == "zip-tickets" ? null : new { disposition = "attachment" });
            Assert.True(owner.Status == HttpStatusCode.Created, $"{path}: {owner.Status} {owner.Body}");
        }

        var calls = Calls();
        // A matching If-None-Match must not turn into a 304 that confirms the content.
        calls.Add(new("GET", "/api/nodes/{id}/content", IfNoneMatch: etags["content"]));
        calls.Add(new("GET", "/api/nodes/{id}/thumbnail", "?size=s", IfNoneMatch: etags["thumbnail?size=s"]));

        var unknownId = Guid.NewGuid();
        var differences = new List<string>();
        foreach (var node in new[] { world.File, world.Folder, world.Loose })
            foreach (var call in calls)
            {
                var what = $"{call.Method} {call.Url(node, world)}";
                var unknown = await AnswerAsync(host, world.Pablo, call.Method, call.Url(unknownId, world), call.Body, call.IfNoneMatch);
                var hidden = await AnswerAsync(host, world.Pablo, call.Method, call.Url(node, world), call.Body, call.IfNoneMatch);

                AssertNoHiddenName(what, hidden);
                var expected = (unknown.Status, unknown.Headers.Replace(unknownId.ToString(), "{id}"), unknown.Body.Replace(unknownId.ToString(), "{id}"));
                var actual = (hidden.Status, hidden.Headers.Replace(node.ToString(), "{id}"), hidden.Body.Replace(node.ToString(), "{id}"));
                if (hidden.Status != HttpStatusCode.NotFound || !hidden.Body.Contains("\"code\":\"node_not_found\"", StringComparison.Ordinal) || expected != actual)
                    differences.Add($"{what}\n  unknown: {expected}\n  hidden:  {actual}");
            }

        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    // Escenario: el nombre de un Nodo sin read no aparece junto a sus hermanos legibles
    [Fact]
    public async Task The_name_of_a_hidden_Node_appears_in_no_listing_breadcrumb_search_trash_ZIP_or_path_lookup()
    {
        await using var host = await StartAsync();
        var world = await SeedAsync(host);
        var space = (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{world.Docs}", null, world.Lucia.Bearer))).GetProperty("spaceId").GetGuid();

        // Each answer must hold something readable, so that an empty answer does not pass.
        var reads = new (string Url, string Holds)[]
        {
            ($"/api/nodes/{world.Docs}/children", "visible.jpg"),
            ($"/api/nodes/{world.Docs}", "Docs"),
            ($"/api/nodes/{world.Visible}", "Docs"),
            ($"/api/nodes/{world.Shared}", "Compartido"),
            ($"/api/nodes/{world.Shared}/children", "compartido.jpg"),
            ($"/api/nodes/{world.Docs}/search?q=jpg", "visible.jpg"),
            ($"/api/nodes/{world.Docs}/search?q=Compartido", "Compartido"),
            ($"/api/spaces/{space}/trash", "visible-borrado.jpg"),
        };
        foreach (var (url, holds) in reads)
        {
            var answer = await AnswerAsync(host, world.Pablo, "GET", url);
            Assert.True(answer.Status == HttpStatusCode.OK && answer.Body.Contains(holds, StringComparison.Ordinal), $"{url}: {answer.Status} {answer.Body}");
            AssertNoHiddenName(url, answer);
        }

        // Searching for the hidden names finds nothing.
        foreach (var query in new[] { "secreto", HiddenFolder })
        {
            var answer = await AnswerAsync(host, world.Pablo, "GET", $"/api/nodes/{world.Docs}/search?q={query}");
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.Empty(JsonNode.Parse(answer.Body)!["items"]!.AsArray());
        }

        // Without write, path-lookup says the same about a path that exists and about one that does not.
        var existing = await AnswerAsync(host, world.Pablo, "POST", $"/api/nodes/{world.Docs}/path-lookup",
            new { paths = new[] { $"{HiddenFolder}/{HiddenFile}", HiddenLooseFile } });
        var missing = await AnswerAsync(host, world.Pablo, "POST", $"/api/nodes/{world.Docs}/path-lookup", new { paths = new[] { "nada/nada.jpg", "nada.jpg" } });
        Assert.Equal((HttpStatusCode.Forbidden, missing.Headers, missing.Body), (existing.Status, existing.Headers, existing.Body));
        AssertNoHiddenName("path-lookup", existing);

        var created = await AnswerAsync(host, world.Pablo, "POST", $"/api/nodes/{world.Docs}/zip-tickets");
        Assert.True(created.Status == HttpStatusCode.Created, created.Body);
        AssertNoHiddenName("zip-tickets", created);
        var zip = await host.SecureClient().GetAsync(JsonNode.Parse(created.Body)!["url"]!.GetValue<string>());
        var bytes = await zip.Content.ReadAsByteArrayAsync();
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("visible.jpg", names);
        Assert.DoesNotContain(names, n => n.Contains("secreto", StringComparison.OrdinalIgnoreCase) || n.Contains(HiddenFolder, StringComparison.OrdinalIgnoreCase));
        AssertNoHiddenName("ZIP headers", new Answer(zip.StatusCode, zip.Content.Headers.ToString(), "", []));
    }
}
