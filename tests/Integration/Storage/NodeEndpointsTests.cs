using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using StorageNode = DeviceCloud.Storage.Domain.Node;
using StorageNodeId = DeviceCloud.Storage.Domain.NodeId;
using StorageNodeKind = DeviceCloud.Storage.Domain.NodeKind;
using StorageNodeName = DeviceCloud.Storage.Domain.NodeName;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0052: create folders, list children and read a Node with its path, with the real Host and PostgreSQL (ADR-0017, integration layer).</summary>
public sealed class NodeEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync(Dictionary<string, string>? extra = null)
    {
        var database = $"nodes_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var settings = new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" };
        foreach (var (k, v) in extra ?? [])
            settings[k] = v;
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, settings: settings);
    }

    /// <summary>"lucia" owns the shared Space "Lucía"; returns her bearer and the root Node.</summary>
    private static async Task<(string Bearer, Guid Root, Guid User)> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, await LoginAsync(host, "root"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await LoginAsync(host, "lucia"), (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static Task<HttpResponseMessage> Folder(OidcTestHost host, string bearer, Guid parent, string name) =>
        SendAsync(host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static async Task<Guid> AddFileAsync(OidcTestHost host, Guid parentId, string name)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var parent = (await nodes.LockParentForInsertAsync(new StorageNodeId(parentId), ct))!;
            var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var file = StorageNode.CreateChild(StorageNodeId.New(), StorageNodeKind.File, StorageNodeName.Create(name), parent, ancestors, 128, null, DateTimeOffset.UtcNow);
            await nodes.AddAsync(file, ct);
            return file.Id.Value;
        }, CancellationToken.None);
    }

    // Escenario: crear una carpeta
    [Fact]
    public async Task The_owner_creates_a_folder_and_GET_returns_the_path_and_audit_and_event_follow()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);

        var response = await Folder(host, bearer, root, "Fotos");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await JsonAsync(response)).GetProperty("id").GetGuid();
        Assert.Equal($"/api/nodes/{id}", response.Headers.Location!.OriginalString);
        var got = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{id}", null, bearer));
        Assert.Equal(new[] { "Lucía", "Fotos" }, got.GetProperty("path").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(root, got.GetProperty("parentId").GetGuid());
        Assert.Equal("folder", got.GetProperty("kind").GetString());
        Assert.Equal("active", got.GetProperty("state").GetString());
        Assert.Equal(10, got.GetProperty("effectiveVersioning").GetProperty("maxVersions").GetInt32());
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.node.created", Outcome: "Succeeded" });
    }

    // Escenario: nombre repetido con otras mayúsculas
    [Fact]
    public async Task A_name_that_differs_only_in_case_is_a_409_name_conflict()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);
        Assert.Equal(HttpStatusCode.Created, (await Folder(host, bearer, root, "Fotos")).StatusCode);

        var response = await Folder(host, bearer, root, "FOTOS");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("name_conflict", await CodeAsync(response));
    }

    // Escenario: carrera de creación
    [Fact]
    public async Task Two_simultaneous_creations_of_the_same_name_give_one_201_and_one_409()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);

        var responses = await Task.WhenAll(Folder(host, bearer, root, "Docs"), Folder(host, bearer, root, "Docs")).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order().ToArray());
        Assert.Equal("name_conflict", await CodeAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict)));
    }

    // Escenario: listado paginado
    [Fact]
    public async Task One_thousand_two_hundred_children_come_in_three_pages_in_order_without_gaps()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);
        var folder = (await JsonAsync(await Folder(host, bearer, root, "Muchos"))).GetProperty("id").GetGuid();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                var parent = (await nodes.LockParentForInsertAsync(new StorageNodeId(folder), ct))!;
                var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
                for (var i = 1; i <= 1200; i++)
                    await nodes.AddAsync(StorageNode.CreateChild(StorageNodeId.New(), StorageNodeKind.Folder, StorageNodeName.Create($"n{i:00000}"), parent, ancestors, 128, null, DateTimeOffset.UtcNow), ct);
                return 0;
            }, CancellationToken.None);
        }

        var names = new List<string>();
        var pages = 0;
        string? cursor = null;
        do
        {
            var page = await JsonAsync(await SendAsync(host, HttpMethod.Get,
                $"/api/nodes/{folder}/children?limit=500" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"), null, bearer));
            pages++;
            names.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(Enumerable.Range(1, 1200).Select(i => $"n{i:00000}").ToArray(), names.ToArray());
    }

    [Fact]
    public async Task A_limit_above_the_maximum_is_capped_and_a_bad_cursor_or_limit_is_a_400()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);

        var capped = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children?limit=100000", null, bearer);
        var badCursor = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children?cursor=%25%25", null, bearer);
        var nulCursor = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children?cursor=AA", null, bearer); // decodes to U+0000
        var badLimit = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children?limit=0", null, bearer);

        Assert.Equal(HttpStatusCode.OK, capped.StatusCode);
        Assert.Equal(("invalid_cursor", HttpStatusCode.BadRequest), (await CodeAsync(badCursor), badCursor.StatusCode));
        Assert.Equal(("invalid_cursor", HttpStatusCode.BadRequest), (await CodeAsync(nulCursor), nulCursor.StatusCode));
        Assert.Equal(("invalid_limit", HttpStatusCode.BadRequest), (await CodeAsync(badLimit), badLimit.StatusCode));
    }

    // Escenario: consultar un Archivo con su Versión actual y la política heredada
    [Fact]
    public async Task GET_a_file_returns_its_current_Version_and_the_effective_versioning_of_the_nearest_ancestor_override()
    {
        await using var host = await StartAsync();
        var (bearer, root, lucia) = await LuciaAsync(host);
        var folder = (await JsonAsync(await Folder(host, bearer, root, "Docs"))).GetProperty("id").GetGuid();
        var file = await AddFileAsync(host, folder, "nota.txt");
        var hash = new DeviceCloud.Storage.Domain.BlobHash(new string('a', 64));
        var mtime = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var by = new DeviceCloud.Storage.Domain.PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, lucia, new DeviceCloud.Storage.Domain.UserId(lucia));
        var versionId = DeviceCloud.Storage.Domain.FileVersionId.New();
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 42, DateTimeOffset.UtcNow, ct);
                await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, DateTimeOffset.UtcNow, ct);
                await sp.GetRequiredService<IFileVersionRepository>().AddAsync(
                    new DeviceCloud.Storage.Domain.FileVersion(versionId, new StorageNodeId(file), hash, 42, mtime, DateTimeOffset.UtcNow, by, null, true), ct);
                await sp.GetRequiredService<INodeVersioningOverrideRepository>().SetAsync(new DeviceCloud.Storage.Domain.NodeVersioningOverride(
                    new StorageNodeId(folder), DeviceCloud.Storage.Domain.VersioningPolicy.Create(true, 3, 15), DateTimeOffset.UtcNow, by), ct);
                return 0;
            }, CancellationToken.None);
        }

        var got = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{file}", null, bearer));
        var listed = (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{folder}/children", null, bearer))).GetProperty("items")[0];

        var current = got.GetProperty("current");
        Assert.Equal(versionId.Value, current.GetProperty("versionId").GetGuid());
        Assert.Equal(42, current.GetProperty("size").GetInt64());
        Assert.Equal(mtime, current.GetProperty("sourceMTime").GetDateTimeOffset());
        Assert.Equal((3, 15), (got.GetProperty("effectiveVersioning").GetProperty("maxVersions").GetInt32(), got.GetProperty("effectiveVersioning").GetProperty("maxAgeDays").GetInt32()));
        Assert.Equal(versionId.Value, listed.GetProperty("current").GetProperty("versionId").GetGuid());
        Assert.Equal(10, (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}", null, bearer))).GetProperty("effectiveVersioning").GetProperty("maxVersions").GetInt32());
    }

    // Escenario: crear bajo un fichero
    [Fact]
    public async Task Creating_a_folder_under_a_file_is_a_400_parent_not_folder_and_listing_a_file_is_a_400_not_a_folder()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);
        var file = await AddFileAsync(host, root, "nota.txt");

        var create = await Folder(host, bearer, file, "Dentro");
        var list = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{file}/children", null, bearer);

        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Equal("parent_not_folder", await CodeAsync(create));
        Assert.Equal(("not_a_folder", HttpStatusCode.BadRequest), (await CodeAsync(list), list.StatusCode));
        var item = (await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children", null, bearer))).GetProperty("items")[0];
        Assert.Equal("file", item.GetProperty("kind").GetString());
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_user_without_relation_to_the_Space_gets_404_node_not_found_and_it_is_audited()
    {
        await using var host = await StartAsync();
        var (_, root, _) = await LuciaAsync(host);
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var pablo = await LoginAsync(host, "pablo");

        var create = await Folder(host, pablo, root, "Intruso");
        var list = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children", null, pablo);

        // Without read the answer is that of an unknown Node (Q90); the audit does not change.
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal("node_not_found", await CodeAsync(create));
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal("node_not_found", await CodeAsync(list));
        // Both denials are of the same principal on the same Node: one entry that counts the repeat (issue 0089).
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var denials = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "storage.access.denied" && e.Outcome == "Denied").ToListAsync();
        Assert.Equal(2, denials.Sum(e => e.RepeatCount));
        Assert.Single(denials);
    }

    // Escenario: Token de solo lectura
    [Fact]
    public async Task A_read_only_Token_lists_with_200_and_cannot_create()
    {
        await using var host = await StartAsync();
        var (_, root, lucia) = await LuciaAsync(host);
        string secret;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), new UserId(lucia), TokenKind.ApiKey, "lectura", generated.Prefix, generated.Hash,
                    TokenScope.Create([root], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            secret = generated.Secret;
        }

        var list = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{root}/children", null, secret);
        var create = await Folder(host, secret, root, "NoDebeCrearse");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(create));
    }

    // Escenario: profundidad máxima
    [Fact]
    public async Task A_folder_below_MaxNodeDepth_is_a_400_max_depth_exceeded()
    {
        await using var host = await StartAsync(new Dictionary<string, string> { ["Storage:MaxNodeDepth"] = "16" });
        var (bearer, root, _) = await LuciaAsync(host);
        var parent = root;
        for (var i = 1; i <= 16; i++) // a child of the root has depth 1: 16 folders reach MaxNodeDepth
        {
            var ok = await Folder(host, bearer, parent, $"c{i}");
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
            parent = (await JsonAsync(ok)).GetProperty("id").GetGuid();
        }

        var tooDeep = await Folder(host, bearer, parent, "demasiado");

        Assert.Equal(HttpStatusCode.BadRequest, tooDeep.StatusCode);
        Assert.Equal("max_depth_exceeded", await CodeAsync(tooDeep));
    }

    [Fact]
    public async Task Unknown_Nodes_and_invalid_names_give_404_and_400()
    {
        await using var host = await StartAsync();
        var (bearer, root, _) = await LuciaAsync(host);

        var missing = await SendAsync(host, HttpMethod.Get, $"/api/nodes/{Guid.NewGuid()}", null, bearer);
        var missingParent = await Folder(host, bearer, Guid.NewGuid(), "X");
        var badName = await Folder(host, bearer, root, "a/b");

        Assert.Equal(("node_not_found", HttpStatusCode.NotFound), (await CodeAsync(missing), missing.StatusCode));
        Assert.Equal(("node_not_found", HttpStatusCode.NotFound), (await CodeAsync(missingParent), missingParent.StatusCode));
        Assert.Equal(("invalid_name", HttpStatusCode.BadRequest), (await CodeAsync(badName), badName.StatusCode));
    }
}
