using DeviceCloud.Storage.Infrastructure.Persistence;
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

/// <summary>Issue 0061: <c>DELETE /api/nodes/{id}</c>, <c>GET /api/spaces/{id}/trash</c> and <c>POST /api/trash/{nodeId}/restore</c> with the real Host and PostgreSQL.</summary>
public sealed class NodeTrashEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"trash_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record World(OidcTestHost Host, string Bearer, string Admin, Guid Space, Guid Root, Guid User);

    /// <summary>"lucia" owns the shared Space "Lucía" (root Node returned).</summary>
    private static async Task<World> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var admin = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new World(host, await LoginAsync(host, "lucia"), admin, body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DeleteAsync(World w, Guid id, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{id}", null, bearer ?? w.Bearer);

    private static Task<HttpResponseMessage> RestoreAsync(World w, Guid id, string? newName = null) =>
        SendAsync(w.Host, HttpMethod.Post, $"/api/trash/{id}/restore", newName is null ? null : new { newName }, w.Bearer);

    private static async Task<JsonElement> TrashAsync(World w) =>
        await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash", null, w.Bearer));

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<string> StateAsync(World w, Guid id) =>
        (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{id}", null, w.Bearer))).GetProperty("state").GetString()!;

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    private static async Task<Guid> AddAsync(OidcTestHost host, Guid parentId, string name, StorageNodeKind kind, Guid? deviceId = null)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        return await scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
        {
            var parent = (await nodes.LockParentForInsertAsync(new StorageNodeId(parentId), ct))!;
            var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
            var node = StorageNode.CreateChild(StorageNodeId.New(), kind, StorageNodeName.Create(name), parent, ancestors, 128,
                deviceId is null ? null : new DeviceCloud.Storage.Domain.DeviceId(deviceId.Value), DateTimeOffset.UtcNow);
            await nodes.AddAsync(node, ct);
            return node.Id.Value;
        }, CancellationToken.None);
    }

    private static async Task<string> TokenAsync(OidcTestHost host, Guid user, Guid scopeNode, params string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new UserId(user), TokenKind.ApiKey, "limitado", generated.Prefix, generated.Hash,
                TokenScope.Create([scopeNode], actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    // Escenarios: enviar una carpeta a la papelera, el nombre queda libre
    [Fact]
    public async Task Deleting_a_folder_answers_200_with_the_count_lists_only_its_root_and_frees_the_name()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var year = await FolderAsync(w, fotos, "2026");
        foreach (var name in new[] { "a.jpg", "b.jpg", "c.jpg" })
            await AddAsync(host, year, name, StorageNodeKind.File);

        var response = await DeleteAsync(w, fotos);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((fotos, 5), (body.GetProperty("trashRootId").GetGuid(), body.GetProperty("nodeCount").GetInt32()));
        var trash = await TrashAsync(w);
        var entry = Assert.Single(trash.GetProperty("items").EnumerateArray());
        Assert.Equal(("Fotos", "/Fotos", "folder", fotos), (entry.GetProperty("name").GetString(), entry.GetProperty("originalPath").GetString(),
            entry.GetProperty("kind").GetString(), entry.GetProperty("nodeId").GetGuid()));
        Assert.Equal(w.User, entry.GetProperty("trashedBy").GetProperty("userId").GetGuid());
        Assert.True(entry.GetProperty("expiresAt").GetDateTimeOffset() > entry.GetProperty("trashedAt").GetDateTimeOffset());
        Assert.Equal("trashed", await StateAsync(w, year));
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.node.trashed", Outcome: "Succeeded" });

        await FolderAsync(w, w.Root, "Fotos"); // 201: the name is free
    }

    // Escenarios: restaurar, restaurar con el nombre ocupado
    [Fact]
    public async Task Restoring_answers_204_audits_it_and_a_busy_name_needs_newName()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var year = await FolderAsync(w, fotos, "2026");
        await DeleteAsync(w, fotos);

        var restored = await RestoreAsync(w, fotos);

        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        Assert.Equal(("active", "active"), (await StateAsync(w, fotos), await StateAsync(w, year)));
        Assert.Empty((await TrashAsync(w)).GetProperty("items").EnumerateArray());
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.node.restored", Outcome: "Succeeded" });

        await DeleteAsync(w, fotos);
        await FolderAsync(w, w.Root, "Fotos");
        var conflict = await RestoreAsync(w, fotos);
        var invalid = await RestoreAsync(w, fotos, "a/b");
        var renamed = await RestoreAsync(w, fotos, "Fotos (restaurada)");

        Assert.Equal((HttpStatusCode.Conflict, "name_conflict"), (conflict.StatusCode, await CodeAsync(conflict)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_name"), (invalid.StatusCode, await CodeAsync(invalid)));
        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
    }

    // Escenarios: padre en la papelera, no es raíz de papelera
    [Fact]
    public async Task A_parent_in_the_trash_and_a_node_that_is_not_a_trash_root_are_409()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var a = await FolderAsync(w, w.Root, "A");
        var b = await FolderAsync(w, a, "B");
        var file = await AddAsync(host, b, "f.txt", StorageNodeKind.File);
        await DeleteAsync(w, b);
        await DeleteAsync(w, a);

        var parentInTrash = await RestoreAsync(w, b);
        var notRoot = await RestoreAsync(w, file);
        var active = await RestoreAsync(w, w.Root);

        Assert.Equal((HttpStatusCode.Conflict, "parent_in_trash"), (parentInTrash.StatusCode, await CodeAsync(parentInTrash)));
        Assert.Equal((HttpStatusCode.Conflict, "not_a_trash_root"), (notRoot.StatusCode, await CodeAsync(notRoot)));
        Assert.Equal((HttpStatusCode.Conflict, "not_in_trash"), (active.StatusCode, await CodeAsync(active)));
    }

    // Escenarios: permiso denegado, Nodo raíz
    [Fact]
    public async Task A_token_without_delete_is_403_and_audited_and_the_root_of_the_space_is_409()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var limited = await TokenAsync(host, w.User, w.Root, "read", "write");

        var denied = await DeleteAsync(w, fotos, limited);
        var root = await DeleteAsync(w, w.Root);

        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (denied.StatusCode, await CodeAsync(denied)));
        Assert.Equal((HttpStatusCode.Conflict, "root_node_immutable"), (root.StatusCode, await CodeAsync(root)));
        Assert.Equal("active", await StateAsync(w, fotos));
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.access.denied", Outcome: "Denied" });
    }

    // Escenario: restaurar un DeviceRoot duplicado
    [Fact]
    public async Task Restoring_a_duplicated_DeviceRoot_is_409_device_root_conflict_and_nothing_changes()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var device = Guid.NewGuid();
        var first = await AddAsync(host, w.Root, "Móvil", StorageNodeKind.DeviceRoot, device);
        await DeleteAsync(w, first);
        await AddAsync(host, w.Root, "Móvil nuevo", StorageNodeKind.DeviceRoot, device);

        var response = await RestoreAsync(w, first);

        Assert.Equal((HttpStatusCode.Conflict, "device_root_conflict"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal("trashed", await StateAsync(w, first));
    }

    [Fact]
    public async Task The_listing_hides_what_a_token_cannot_read_and_unknown_ids_and_limits_are_rejected()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var visible = await FolderAsync(w, w.Root, "Visible");
        var hidden = await FolderAsync(w, w.Root, "Oculta");
        await DeleteAsync(w, visible);
        await DeleteAsync(w, hidden);
        var onlyVisible = await TokenAsync(host, w.User, visible, "read");

        var listing = await JsonAsync(await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash", null, onlyVisible));
        var unknown = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{Guid.NewGuid()}/trash", null, w.Bearer);
        var badLimit = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash?limit=0", null, w.Bearer);
        var missing = await DeleteAsync(w, Guid.NewGuid());

        Assert.Equal([visible], listing.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("nodeId").GetGuid()).ToArray());
        Assert.Equal((HttpStatusCode.NotFound, "space_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_limit"), (badLimit.StatusCode, await CodeAsync(badLimit)));
        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (missing.StatusCode, await CodeAsync(missing)));
    }

    // Revisión: un cursor manipulado es 400 invalid_cursor, no 500
    [Theory]
    [InlineData("eA")] // "x"
    [InlineData("MXxubw")] // "1|no"
    [InlineData("OTk5OTk5OTk5OTk5OTk5OTk5OTl8MDAwMDAwMDAtMDAwMC0wMDAwLTAwMDAtMDAwMDAwMDAwMDAw")] // ticks out of range
    public async Task A_tampered_cursor_is_400_invalid_cursor(string cursor)
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        await DeleteAsync(w, await FolderAsync(w, w.Root, "Fotos"));

        var response = await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash?cursor={cursor}", null, w.Bearer);

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_cursor"), (response.StatusCode, await CodeAsync(response)));
    }

    // Issue 0178: el Nodo cambia de Espacio en cada intento (harness con SQL directo; el movimiento real llega con 0143).
    [Fact]
    public async Task A_Space_that_changes_on_every_attempt_is_503_storage_busy_with_Retry_After()
    {
        var database = $"trash_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var hook = new ScriptedLockHook();
        await using var host = await OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: services => services.AddSingleton<IStorageLockHook>(hook));
        var w = await LuciaAsync(host);
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Otro", ownerUserId = w.User }, w.Admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var other = await JsonAsync(created);
        var (otherSpace, otherRoot) = (other.GetProperty("id").GetGuid(), other.GetProperty("rootNodeId").GetGuid());
        var folder = await FolderAsync(w, w.Root, "Viajes");
        hook.OnLock = (point, key, _) => point != StorageLockPoints.Tree ? Task.CompletedTask
            : Guid.Parse(key) == w.Space
                ? TreeMoveHarness.MoveAsync(connectionString, folder, otherRoot, otherSpace)
                : TreeMoveHarness.MoveAsync(connectionString, folder, w.Root, w.Space);

        var response = await DeleteAsync(w, folder);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("storage_busy", await CodeAsync(response));
        Assert.NotNull(response.Headers.RetryAfter);
        hook.OnLock = null;
        Assert.Equal("active", await StateAsync(w, folder));
    }
}
