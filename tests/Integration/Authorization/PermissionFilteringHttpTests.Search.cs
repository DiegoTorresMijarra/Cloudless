using System.Net;
using System.Text;
using System.Text.Json;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Integration.Tests.Backup;
using DeviceCloud.Storage.Application.Settings;
using DeviceCloud.Storage.Domain;
using DeviceCloud.Storage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;
using Xunit;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0140 over HTTP: search by name, its limits and its plan.</summary>
public sealed partial class PermissionFilteringHttpTests
{
    private static Task<HttpResponseMessage> SearchAsync(HttpClient client, Guid node, string q, string extra = "") =>
        client.GetAsync($"/api/nodes/{node}/search?q={Uri.EscapeDataString(q)}{extra}");

    private static async Task<JsonElement> SearchOkAsync(HttpClient client, Guid node, string q, string extra = "")
    {
        var response = await SearchAsync(client, node, q, extra);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static List<string> PathNames(JsonElement item) =>
        item.GetProperty("path").EnumerateArray().Select(s => s.TryGetProperty("name", out var n) ? n.GetString()! : "(hidden)").ToList();

    private static Task AddVersionAsync(Rig rig, Guid node, Guid user, long size, string hash) => rig.ExecuteAsync(
        $"""
        INSERT INTO storage.blobs ("Hash", "Size", "ReservedAt", "StoredAt", "RefCount", "State") VALUES ('{hash}', {size}, now(), now(), 1, 'Present');
        INSERT INTO storage.file_versions ("Id", "NodeId", "BlobHash", "Size", "SourceMTime", "UploadedAt", "UploadedByType", "UploadedById", "UploadedByUserId", "IsCurrent")
        VALUES (gen_random_uuid(), '{node}', '{hash}', {size}, now(), now(), 'User', '{user}', '{user}', true);
        """);

    // Escenario: buscar sin distinguir mayúsculas y en profundidad
    [Fact]
    public async Task A_search_finds_descendants_ignoring_case_with_their_path()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        var playa2023 = await rig.FileAsync(viajes, "Playa 2023.jpg");
        await rig.FileAsync(viajes, "playa-2024.png");
        await rig.FileAsync(viajes, "Montaña.jpg");
        var fotos = await rig.FolderAsync(viajes, "Fotos");
        await rig.FileAsync(fotos, "PLAYA.heic");
        await AddVersionAsync(rig, playa2023, lucia, 1234, new string('a', 64));
        var client = rig.Client(bearer);

        var page = await SearchOkAsync(client, viajes, "playa");

        Assert.Equal(["Playa 2023.jpg", "playa-2024.png", "PLAYA.heic"], Names(page));
        Assert.Null(Cursor(page));
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["Viajes"], PathNames(items[0]));
        Assert.Equal(["Viajes", "Fotos"], PathNames(items[2]));
        Assert.Equal(viajes, items[0].GetProperty("parentId").GetGuid());
        Assert.Equal(fotos, items[2].GetProperty("parentId").GetGuid());
        Assert.Equal("file", items[0].GetProperty("kind").GetString());
        Assert.Equal(1234, items[0].GetProperty("current").GetProperty("size").GetInt64());
        Assert.Equal(["size", "uploadedAt"], items[0].GetProperty("current").EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("current").ValueKind);

        // The searched Node is never a result of itself; a NFD term finds an NFC name; a folder is a result too.
        Assert.Empty(Names(await SearchOkAsync(client, viajes, "viajes")));
        Assert.Equal(["Montaña.jpg"], Names(await SearchOkAsync(client, viajes, "monta\u006E\u0303a")));
        Assert.Equal(["Viajes"], Names(await SearchOkAsync(client, tree.Root, "viajes")));
        // A File has no descendants, and no name contains a NUL.
        Assert.Empty(Names(await SearchOkAsync(client, playa2023, "playa")));
        Assert.Empty(Names(await SearchOkAsync(client, viajes, "pla\0ya")));
    }

    // storage.md section 12.2: the current Versions of a page are read in one batch, never file by file.
    [Theory]
    [InlineData("search?q=photo")]
    [InlineData("children?limit=100")]
    public async Task The_SQL_of_a_page_does_not_grow_with_its_files(string route)
    {
        var recorder = new CommandRecorder();
        await using var rig = await StartAsync(configureServices: services =>
            services.ConfigureDbContext<StorageDbContext>(o => o.AddInterceptors(recorder)));
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        var client = rig.Client(bearer);

        async Task<int> CommandsAsync(int files)
        {
            var folder = await rig.FolderAsync(tree.Root, $"Folder {files}");
            for (var i = 0; i < files; i++)
            {
                var file = await rig.FileAsync(folder, $"photo {i:00}.jpg");
                await AddVersionAsync(rig, file, lucia, 100 + i, $"{files:x2}{i:x2}".PadLeft(64, '0'));
            }
            recorder.Clear();

            var response = await client.GetAsync($"/api/nodes/{folder}/{route}");

            var commands = recorder.Commands;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var items = (await BodyAsync(response)).GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(Enumerable.Range(100, files).Select(s => (long)s), items.Select(x => x.GetProperty("current").GetProperty("size").GetInt64()));
            return commands.Count;
        }

        Assert.Equal(await CommandsAsync(2), await CommandsAsync(12));
    }

    // Escenario: comodines literales
    [Fact]
    public async Task Wildcards_of_the_term_are_literal()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        await rig.FileAsync(tree.Root, "50%_descuento.pdf");
        await rig.FileAsync(tree.Root, "50 descuento.pdf");
        await rig.FileAsync(tree.Root, @"a_b.txt");
        await rig.FileAsync(tree.Root, @"axb.txt");

        Assert.Equal(["50%_descuento.pdf"], Names(await SearchOkAsync(rig.Client(bearer), tree.Root, "50%_")));
        Assert.Equal(["a_b.txt"], Names(await SearchOkAsync(rig.Client(bearer), tree.Root, "a_b")));
    }

    [Fact]
    public async Task Trashed_nodes_are_not_found()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        var folder = await rig.FolderAsync(tree.Root, "Viejo");
        await rig.FileAsync(folder, "playa-1.jpg");
        await rig.FileAsync(tree.Root, "playa-2.jpg");
        var client = rig.Client(bearer);

        Assert.True((await client.DeleteAsync($"/api/nodes/{folder}")).IsSuccessStatusCode);

        Assert.Equal(["playa-2.jpg"], Names(await SearchOkAsync(client, tree.Root, "playa")));
    }

    // Escenarios: los resultados sin permiso no aparecen; las migas se recortan
    [Fact]
    public async Task Results_without_read_are_left_out_and_hidden_segments_are_collapsed()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        await rig.FileAsync(viajes, "playa.jpg");
        var privado = await rig.FolderAsync(viajes, "Privado");
        await rig.FileAsync(privado, "playa-secreta.jpg");
        var deep = await rig.FolderAsync(privado, "Deep");
        var shared = await rig.FileAsync(deep, "playa-compartida.jpg");
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, viajes, principal, Actions.Read);
        await rig.GrantAsync(tree, privado, principal, Actions.None, Actions.Read);
        await rig.GrantAsync(tree, shared, principal, Actions.Read);

        var page = await SearchOkAsync(rig.Client(pabloBearer), viajes, "playa");

        Assert.Equal(["playa-compartida.jpg", "playa.jpg"], Names(page));
        var item = page.GetProperty("items")[0];
        var path = item.GetProperty("path").EnumerateArray().ToList();
        Assert.Equal(2, path.Count);
        Assert.Equal("Viajes", path[0].GetProperty("name").GetString());
        AssertHidden(path[1]);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("parentId").ValueKind);
        Assert.DoesNotContain("Privado", page.GetRawText());
        Assert.DoesNotContain("Deep", page.GetRawText());
    }

    // Escenarios: término demasiado corto; mínimo configurable
    [Fact]
    public async Task The_length_of_the_term_is_checked_and_the_minimum_is_configurable()
    {
        await using (var rig = await StartAsync())
        {
            var (lucia, bearer) = await rig.UserAsync("lucia");
            var tree = await rig.SeedSpaceAsync(lucia);
            var client = rig.Client(bearer);
            foreach (var q in new[] { "ab", "", "a\u0301b" + "" })
                await AssertCodeAsync(await SearchAsync(client, tree.Root, q), HttpStatusCode.BadRequest, "search_query_too_short");
            await AssertCodeAsync(await client.GetAsync($"/api/nodes/{tree.Root}/search"), HttpStatusCode.BadRequest, "search_query_too_short");
            Assert.Equal(3, (await BodyAsync(await SearchAsync(client, tree.Root, "ab"))).GetProperty("minChars").GetInt32());
            await SearchOkAsync(client, tree.Root, new string('a', 100));
            await AssertCodeAsync(await SearchAsync(client, tree.Root, new string('a', 101)), HttpStatusCode.BadRequest, "search_query_too_long");
            await AssertCodeAsync(await SearchAsync(client, tree.Root, "abc", "&limit=0"), HttpStatusCode.BadRequest, "invalid_limit");
        }

        await using (var rig = await StartAsync(new Dictionary<string, string> { ["Storage:SearchMinChars"] = "4" }))
        {
            var (lucia, bearer) = await rig.UserAsync("lucia");
            var tree = await rig.SeedSpaceAsync(lucia);
            var client = rig.Client(bearer);
            var limits = await BodyAsync(await client.GetAsync("/api/storage/limits"));
            Assert.Equal(4, limits.GetProperty("searchMinChars").GetInt32());
            var response = await SearchAsync(client, tree.Root, "pla");
            await AssertCodeAsync(response, HttpStatusCode.BadRequest, "search_query_too_short");
            Assert.Equal(4, (await BodyAsync(response)).GetProperty("minChars").GetInt32());
        }
    }

    [Fact]
    public async Task The_limits_are_for_a_pwa_session_only()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        var defaults = new StorageSettingsSnapshot();

        var limits = await BodyAsync(await rig.Client(bearer).GetAsync("/api/storage/limits"));
        var (_, token) = await rig.TokenAsync(lucia, tree.Root);

        Assert.Equal(3, limits.GetProperty("searchMinChars").GetInt32());
        Assert.Equal(defaults.Zip.MaxFiles, limits.GetProperty("zipMaxFiles").GetInt32());
        Assert.Equal(defaults.Zip.MaxBytes, limits.GetProperty("zipMaxBytes").GetInt64());
        await AssertCodeAsync(await rig.Client(token).GetAsync("/api/storage/limits"), HttpStatusCode.Forbidden, "interactive_session_required");
    }

    // Escenario: 404 sin lectura; el superadmin queda auditado
    [Fact]
    public async Task A_search_without_read_answers_404_and_both_accesses_are_audited()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (_, pabloBearer) = await rig.UserAsync("pablo");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var tree = await rig.SeedSpaceAsync(lucia);
        var privado = await rig.FolderAsync(tree.Root, "Privado");
        await rig.FileAsync(privado, "playa.jpg");

        await AssertCodeAsync(await SearchAsync(rig.Client(pabloBearer), privado, "playa"), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await SearchAsync(rig.Client(pabloBearer), Guid.NewGuid(), "playa"), HttpStatusCode.NotFound, "node_not_found");

        var denied = Assert.Single(await rig.AuditAsync("storage.access.denied"), e => e.NodeId == privado);
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal(["playa.jpg"], Names(await SearchOkAsync(rig.Client(rootBearer), privado, "playa")));
        Assert.Single(await rig.AuditAsync("storage.superadmin.access"));
    }

    // Escenario: el cursor no revela nombres de Nodos ocultos; y la cota de candidatos examinados
    [Fact]
    public async Task A_cursor_stopped_at_a_hidden_node_is_opaque_and_goes_on_from_there()
    {
        await using var rig = await StartAsync(new Dictionary<string, string> { ["Storage:SearchMaxScan"] = "200" });
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        var privado = await rig.FolderAsync(viajes, "Privado");
        await rig.AddAsync(privado, NodeKind.File, null, Enumerable.Range(0, 200).Select(i => $"playa-secreta-{i:000}.jpg").ToArray());
        await rig.FileAsync(viajes, "playa-zeta.jpg");
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, viajes, principal, Actions.Read);
        await rig.GrantAsync(tree, privado, principal, Actions.None, Actions.Read);
        var client = rig.Client(pabloBearer);

        var first = await SearchOkAsync(client, viajes, "playa");

        Assert.Empty(Names(first));
        var cursor = Cursor(first);
        Assert.NotNull(cursor);
        var bytes = System.Buffers.Text.Base64Url.DecodeFromChars(cursor);
        foreach (var text in new[] { Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes), cursor })
        {
            Assert.DoesNotContain("secreta", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(["playa-zeta.jpg"], Names(await SearchOkAsync(client, viajes, "playa", $"&cursor={cursor}")));
    }

    [Fact]
    public async Task Pages_follow_the_order_of_name_and_id_and_the_cursor_is_bound_to_user_node_and_term()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var one = await rig.FolderAsync(tree.Root, "uno");
        var two = await rig.FolderAsync(tree.Root, "dos");
        await rig.AddAsync(one, NodeKind.File, null, "playa.jpg", "playa-b.jpg");
        await rig.AddAsync(two, NodeKind.File, null, "playa.jpg", "playa-a.jpg");
        await rig.GrantAsync(tree, tree.Root, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read);
        var client = rig.Client(bearer);

        var names = new List<string>();
        var ids = new List<Guid>();
        string? cursor = null, firstCursor = null;
        do
        {
            var page = await SearchOkAsync(client, tree.Root, "playa", "&limit=1" + (cursor is null ? "" : $"&cursor={cursor}"));
            names.AddRange(Names(page));
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
            cursor = Cursor(page);
            firstCursor ??= cursor;
        } while (cursor is not null);

        Assert.Equal(["playa-a.jpg", "playa-b.jpg", "playa.jpg", "playa.jpg"], names);
        Assert.Equal(4, ids.Distinct().Count());
        // The same term in another case is the same search.
        await SearchOkAsync(client, tree.Root, "PLAYA", $"&cursor={firstCursor}");
        foreach (var (who, node, q) in new[] { (client, tree.Root, "playa-"), (client, one, "playa"), (rig.Client(pabloBearer), tree.Root, "playa") })
            await AssertCodeAsync(await SearchAsync(who, node, q, $"&cursor={firstCursor}"), HttpStatusCode.BadRequest, "invalid_cursor");
        await AssertCodeAsync(await client.GetAsync($"/api/nodes/{tree.Root}/children?cursor={firstCursor}"), HttpStatusCode.BadRequest, "invalid_cursor");
    }

    // Escenario: índice trigram con 100 000 Nodos
    [Fact]
    public async Task With_100_000_nodes_the_search_uses_the_trigram_index()
    {
        await using var rig = await StartAsync();
        var (lucia, bearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedSpaceAsync(lucia);
        // 1 000 folders with 99 files each; one file in 5 000 matches the term.
        await rig.ExecuteAsync($"""
            CREATE TEMP TABLE seed AS
                SELECT f AS folder, 0 AS file, gen_random_uuid() AS id, 'folder-' || f AS name FROM generate_series(1, 1000) f
                UNION ALL
                SELECT f, g, gen_random_uuid(), CASE WHEN (f * 99 + g) % 5000 = 0 THEN 'playa-' ELSE 'img-' END || md5(f || '-' || g) || '.jpg'
                FROM generate_series(1, 1000) f, generate_series(1, 99) g;
            CREATE INDEX ON seed (folder, file);
            ANALYZE seed;
            INSERT INTO storage.nodes ("Id", "SpaceId", "ParentId", "Kind", "State", "Name", "NormalizedName", "CreatedAt", "UpdatedAt")
                SELECT s.id, '{tree.Space}', COALESCE(p.id, '{tree.Root}'), CASE WHEN s.file = 0 THEN 'Folder' ELSE 'File' END, 'Active', s.name, upper(s.name), now(), now()
                FROM seed s LEFT JOIN seed p ON s.file > 0 AND p.folder = s.folder AND p.file = 0
                ORDER BY s.file;
            INSERT INTO storage.node_closure ("AncestorId", "DescendantId", "Depth")
                SELECT id, id, 0 FROM seed
                UNION ALL SELECT '{tree.Root}', id, CASE WHEN file = 0 THEN 1 ELSE 2 END FROM seed
                UNION ALL SELECT p.id, s.id, 1 FROM seed s JOIN seed p ON p.folder = s.folder AND p.file = 0 WHERE s.file > 0;
            ANALYZE storage.nodes;
            ANALYZE storage.node_closure;
            """);
        var folder = await FirstFolderAsync(rig, tree);

        foreach (var (root, after) in new[] { (tree.Root, false), (tree.Root, true), (folder, false) })
        {
            var plan = await rig.ExplainAsync(NodeSearchSql.Descendants(after),
                new NpgsqlParameter("root", root), new NpgsqlParameter("pattern", "%PLAYA%"), new NpgsqlParameter("take", 101),
                new NpgsqlParameter("afterName", "PLAYA-5"), new NpgsqlParameter("afterId", Guid.Empty));
            // Under one small folder the closure is the selective side and either plan is right; the whole Space must use the trigram index.
            if (root == tree.Root)
                Assert.True(plan.Contains("ix_nodes_name_trgm", StringComparison.Ordinal), plan);
        }

        var page = await SearchOkAsync(rig.Client(bearer), tree.Root, "playa");
        Assert.Equal(19, Names(page).Count);
    }

    private static async Task<Guid> FirstFolderAsync(Rig rig, Tree tree) =>
        (Guid)(await rig.ScalarAsync($"""SELECT "Id" FROM storage.nodes WHERE "ParentId" = '{tree.Root}' AND "Name" = 'folder-1'"""))!;
}
