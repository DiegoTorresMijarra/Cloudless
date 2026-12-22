using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Nodes;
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

/// <summary>Issue 0053: <c>PATCH /api/nodes/{id}</c> with the real Host and PostgreSQL (ADR-0017, integration layer).</summary>
public sealed class NodeMoveEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"moves_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record World(OidcTestHost Host, string Bearer, string Admin, Guid Root, Guid User);

    /// <summary>"lucia" owns the shared Space "Lucía" (root Node returned).</summary>
    private static async Task<World> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var admin = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new World(host, await LoginAsync(host, "lucia"), admin, (await JsonAsync(created)).GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PatchAsync(World w, Guid id, object body, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{id}", body, bearer ?? w.Bearer);

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<JsonElement> GetAsync(World w, Guid id) =>
        await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{id}", null, w.Bearer));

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
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.Ai);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new UserId(user), TokenKind.Ai, "limitado", generated.Prefix, generated.Hash,
                TokenScope.Create([scopeNode], actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    // Escenarios: renombrar y mover un subárbol
    [Fact]
    public async Task Rename_and_move_answer_204_change_the_path_and_are_audited()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var y2026 = await FolderAsync(w, fotos, "2026");
        var archivo = await FolderAsync(w, w.Root, "Archivo");

        var rename = await PatchAsync(w, fotos, new { name = "Fotografías" });
        var move = await PatchAsync(w, y2026, new { parentId = archivo });

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (rename.StatusCode, move.StatusCode));
        Assert.Equal("Fotografías", (await GetAsync(w, fotos)).GetProperty("name").GetString());
        Assert.Equal(new[] { "Lucía", "Archivo", "2026" }, (await GetAsync(w, y2026)).GetProperty("path").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToArray());
        var audit = await AuditAsync(host);
        Assert.Contains(audit, a => a is { Action: "storage.node.renamed", Outcome: "Succeeded" });
        Assert.Contains(audit, a => a is { Action: "storage.node.moved", Outcome: "Succeeded" });
    }

    // Escenarios: colisión de nombre, mover dentro de sí mismo, Nodo raíz
    [Fact]
    public async Task Name_conflict_is_409_invalid_move_is_400_and_the_root_is_409_root_node_immutable()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var y2026 = await FolderAsync(w, fotos, "2026");
        var archivo = await FolderAsync(w, w.Root, "Archivo");
        await FolderAsync(w, archivo, "2026");

        var conflict = await PatchAsync(w, y2026, new { parentId = archivo });
        var inside = await PatchAsync(w, fotos, new { parentId = y2026 });
        var root = await PatchAsync(w, w.Root, new { name = "Otro" });

        Assert.Equal((HttpStatusCode.Conflict, "name_conflict"), (conflict.StatusCode, await CodeAsync(conflict)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_move"), (inside.StatusCode, await CodeAsync(inside)));
        Assert.Equal((HttpStatusCode.Conflict, "root_node_immutable"), (root.StatusCode, await CodeAsync(root)));
        Assert.Equal(fotos, (await GetAsync(w, y2026)).GetProperty("parentId").GetGuid());
    }

    // Escenarios: mover a otro Espacio y DeviceRoot
    [Fact]
    public async Task A_DeviceRoot_moves_inside_its_Space_and_not_to_another_Space()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var familia = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Familia", ownerUserId = w.User }, w.Admin);
        var familiaRoot = (await JsonAsync(familia)).GetProperty("rootNodeId").GetGuid();
        var device = Guid.NewGuid();
        var movil = await AddAsync(host, w.Root, "Móvil", StorageNodeKind.DeviceRoot, device);
        var backups = await FolderAsync(w, w.Root, "Backups");
        var carpeta = await FolderAsync(w, w.Root, "Carpeta");

        var inside = await PatchAsync(w, movil, new { parentId = backups });
        var other = await PatchAsync(w, movil, new { parentId = familiaRoot });
        var folderOther = await PatchAsync(w, carpeta, new { parentId = familiaRoot });

        Assert.Equal(HttpStatusCode.NoContent, inside.StatusCode);
        var got = await GetAsync(w, movil);
        Assert.Equal(("deviceroot", device, backups), (got.GetProperty("kind").GetString(), got.GetProperty("deviceId").GetGuid(), got.GetProperty("parentId").GetGuid()));
        Assert.Equal((HttpStatusCode.Conflict, "cross_space_move_not_supported"), (other.StatusCode, await CodeAsync(other)));
        Assert.Equal((HttpStatusCode.Conflict, "cross_space_move_not_supported"), (folderOther.StatusCode, await CodeAsync(folderOther)));
    }

    // Escenario: un Dispositivo no saca su DeviceRoot de su alcance (0217 lo cierra después a la sesión Device; aquí, la autorización)
    [Fact]
    public async Task A_Device_cannot_move_its_DeviceRoot_out_of_its_reach()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var device = Guid.NewGuid();
        var movil = await AddAsync(host, w.Root, "Móvil", StorageNodeKind.DeviceRoot, device);
        var backups = await FolderAsync(w, w.Root, "Backups");
        var principal = new DeviceCloud.Identity.Contracts.CurrentPrincipal(DeviceCloud.Identity.Contracts.PrincipalType.Device, device, w.User, DeviceCloud.Identity.Contracts.GlobalRole.User, null, Guid.NewGuid(), DeviceCloud.Identity.Contracts.SessionKind.Device);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var failure = await Assert.ThrowsAsync<NodeException>(() =>
                scope.ServiceProvider.GetRequiredService<NodeMoves>().UpdateAsync(principal, movil, new UpdateNodeCommand(null, backups), null, CancellationToken.None));
            Assert.Equal("node_action_denied", failure.Code);
        }

        Assert.Equal(w.Root, (await GetAsync(w, movil)).GetProperty("parentId").GetGuid());
        Assert.Contains(await AuditAsync(host), a => a is { Action: "storage.access.denied", Outcome: "Denied" });
    }

    // Escenarios: Token de solo lectura y Token sin write en el destino
    [Fact]
    public async Task Tokens_without_move_or_without_write_on_the_destination_are_denied_and_nothing_changes()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var archivo = await FolderAsync(w, w.Root, "Archivo");
        var readOnly = await TokenAsync(host, w.User, w.Root, "read", "write");
        var noWriteAtDestination = await TokenAsync(host, w.User, fotos, "read", "move");

        var rename = await PatchAsync(w, fotos, new { name = "Otro" }, readOnly);
        var move = await PatchAsync(w, fotos, new { parentId = archivo }, noWriteAtDestination);

        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (rename.StatusCode, await CodeAsync(rename)));
        // The destination is outside the subtree of the Token, which therefore cannot read it either (Q90).
        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (move.StatusCode, await CodeAsync(move)));
        var got = await GetAsync(w, fotos);
        Assert.Equal(("Fotos", w.Root), (got.GetProperty("name").GetString(), got.GetProperty("parentId").GetGuid()));
        Assert.Equal(2, (await AuditAsync(host)).Count(a => a is { Action: "storage.access.denied", Outcome: "Denied" }));
    }

    // Escenario: mover a una carpeta con política más estricta
    [Fact]
    public async Task A_stricter_destination_is_409_confirmation_required_with_affectedVersions_and_confirm_true_is_204()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");
        var doc = await AddAsync(host, fotos, "doc.txt", StorageNodeKind.File);
        var archivo = await FolderAsync(w, w.Root, "Archivo");
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var by = new DeviceCloud.Storage.Domain.PrincipalRef(DeviceCloud.Storage.Domain.PrincipalType.User, w.User, new DeviceCloud.Storage.Domain.UserId(w.User));
            await sp.GetRequiredService<IStorageUnitOfWork>().ExecuteAsync(async ct =>
            {
                for (var i = 0; i <= 8; i++) // 8 non-current Versions and the current one
                {
                    var hash = new DeviceCloud.Storage.Domain.BlobHash((i + 1).ToString("x").PadLeft(64, '0'));
                    await sp.GetRequiredService<IBlobIndex>().ReserveAsync(hash, 10, DateTimeOffset.UtcNow, ct);
                    await sp.GetRequiredService<IBlobIndex>().ConfirmAsync(hash, DateTimeOffset.UtcNow, ct);
                    await sp.GetRequiredService<IFileVersionRepository>().AddAsync(new DeviceCloud.Storage.Domain.FileVersion(
                        DeviceCloud.Storage.Domain.FileVersionId.New(), new StorageNodeId(doc), hash, 10, DateTimeOffset.UtcNow.AddDays(i - 8),
                        DateTimeOffset.UtcNow, by, null, i == 8, i < 8 ? DateTimeOffset.UtcNow : null), ct);
                }
                await sp.GetRequiredService<INodeVersioningOverrideRepository>().SetAsync(new DeviceCloud.Storage.Domain.NodeVersioningOverride(
                    new StorageNodeId(archivo), DeviceCloud.Storage.Domain.VersioningPolicy.Create(true, 3, null), DateTimeOffset.UtcNow, by), ct);
                return 0;
            }, CancellationToken.None);
        }

        var first = await PatchAsync(w, fotos, new { parentId = archivo });
        var body = await JsonAsync(first);

        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Equal(("confirmation_required", 5), (body.GetProperty("code").GetString(), body.GetProperty("affectedVersions").GetInt32()));
        Assert.Equal(w.Root, (await GetAsync(w, fotos)).GetProperty("parentId").GetGuid());

        var confirmed = await PatchAsync(w, fotos, new { parentId = archivo, confirm = true });

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(archivo, (await GetAsync(w, fotos)).GetProperty("parentId").GetGuid());
    }

    [Fact]
    public async Task Unknown_Nodes_and_invalid_names_give_404_and_400()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var fotos = await FolderAsync(w, w.Root, "Fotos");

        var missing = await PatchAsync(w, Guid.NewGuid(), new { name = "X" });
        var missingParent = await PatchAsync(w, fotos, new { parentId = Guid.NewGuid() });
        var badName = await PatchAsync(w, fotos, new { name = "a/b" });

        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (missing.StatusCode, await CodeAsync(missing)));
        Assert.Equal((HttpStatusCode.NotFound, "node_not_found"), (missingParent.StatusCode, await CodeAsync(missingParent)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_name"), (badName.StatusCode, await CodeAsync(badName)));
    }
}
