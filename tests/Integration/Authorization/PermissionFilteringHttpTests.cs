using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Actions = DeviceCloud.Authorization.Domain.NodeActions;
using StorageDeviceId = DeviceCloud.Storage.Domain.DeviceId;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>Issue 0139 over HTTP: filtered listings, trimmed breadcrumbs and opaque cursors.</summary>
public sealed partial class PermissionFilteringHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class Rig(OidcTestHost host, string connectionString) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;

        public HttpClient Client(string bearer)
        {
            var client = Host.SecureClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            return client;
        }

        /// <summary>A real Identity user (Active, or Deactivated) and a PWA bearer for it.</summary>
        public async Task<(Guid Id, string Bearer)> UserAsync(string name, string role = "user", bool deactivated = false)
        {
            var now = DateTimeOffset.UtcNow;
            var user = User.Create(DeviceCloud.Identity.Domain.UserId.New(), UserName.Create(name), $"Display {name}", role switch { "admin" => GlobalRole.Admin, "superadmin" => GlobalRole.Superadmin, _ => GlobalRole.User }, null, now);
            user.Activate(now);
            await using (var scope = Host.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user, CancellationToken.None);
            if (deactivated)
            {
                await using var scope = Host.Factory.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
                var loaded = (await users.GetAsync(user.Id, CancellationToken.None))!;
                loaded.Deactivate(loaded.Id, now);
                await users.UpdateAsync(loaded, CancellationToken.None);
            }
            return (user.Id.Value, await Host.MintAsync("pwa", user.Id.Value, role: role));
        }

        public async Task<(Guid Id, string Bearer)> TokenAsync(Guid owner, Guid node)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.Ai);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), new DeviceCloud.Identity.Domain.UserId(owner), TokenKind.Ai, "fixture", generated.Prefix, generated.Hash,
                    TokenScope.Create([node], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            return (owner, generated.Secret);
        }

        public async Task<Tree> SeedSpaceAsync(Guid owner, string spaceName = "Lucía")
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(spaceName), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            return new Tree(space.Id.Value, root.Id.Value);
        }

        public async Task<Guid> FolderAsync(Guid parent, string name) => (await AddAsync(parent, NodeKind.Folder, null, name))[0];

        public async Task<Guid> FileAsync(Guid parent, string name) => (await AddAsync(parent, NodeKind.File, null, name))[0];

        public async Task<Guid> DeviceRootAsync(Guid parent, string name, Guid device) => (await AddAsync(parent, NodeKind.DeviceRoot, device, name))[0];

        /// <summary>Several children of one folder in a single transaction.</summary>
        public async Task<List<Guid>> AddAsync(Guid parentId, NodeKind kind, Guid? device, params string[] names)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var nodes = scope.ServiceProvider.GetRequiredService<INodeRepository>();
            var unit = scope.ServiceProvider.GetRequiredService<IStorageUnitOfWork>();
            return await unit.ExecuteAsync(async ct =>
            {
                var parent = await nodes.LockParentForInsertAsync(new NodeId(parentId), ct) ?? throw new InvalidOperationException("no parent");
                var ancestors = (await nodes.GetAncestorsAsync(parent.Id, ct)).Skip(1).Select(a => a.Node).ToList();
                var ids = new List<Guid>();
                foreach (var name in names)
                {
                    var child = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), parent, ancestors, 128,
                        device is { } d ? new DeviceCloud.Storage.Domain.DeviceId(d) : null, DateTimeOffset.UtcNow);
                    await nodes.AddAsync(child, ct);
                    ids.Add(child.Id.Value);
                }
                return ids;
            }, CancellationToken.None);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        public async Task<string> ExplainAsync(string sql, params NpgsqlParameter[] parameters)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("EXPLAIN " + sql, connection);
            command.Parameters.AddRange(parameters.Where(p => sql.Contains('@' + p.ParameterName, StringComparison.Ordinal)).ToArray());
            await using var reader = await command.ExecuteReaderAsync();
            var plan = new System.Text.StringBuilder();
            while (await reader.ReadAsync())
                plan.AppendLine(reader.GetString(0));
            return plan.ToString();
        }

        public async Task GrantAsync(Tree tree, Guid node, AcePrincipal principal, Actions allow, Actions deny = Actions.None)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>();
            var acls = scope.ServiceProvider.GetRequiredService<INodeAclRepository>();
            await unitOfWork.ExecuteAsync(async ct =>
            {
                var acl = await acls.LockForUpdateAsync(node, tree.Space, ct);
                acl.PutAce(Ace.Create(principal, allow, deny), 256);
                acl.Stamp(Guid.NewGuid(), DateTimeOffset.UtcNow);
                await acls.SaveAsync(acl, ct);
                return 0;
            }, CancellationToken.None);
        }

        public async Task<Guid> GroupAsync(string name, params Guid[] members)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var groups = scope.ServiceProvider.GetRequiredService<IGroupRepository>();
            var group = UserGroup.Create(Guid.NewGuid(), name, null, Guid.NewGuid(), DateTimeOffset.UtcNow);
            await groups.AddAsync(group, CancellationToken.None);
            foreach (var member in members)
                await groups.AddMemberAsync(group.Id, member, member, DateTimeOffset.UtcNow, CancellationToken.None);
            return group.Id;
        }

        public async Task<List<AuditEntry>> AuditAsync(string action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        }

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync(IReadOnlyDictionary<string, string>? extra = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var database = $"filter_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var settings = new Dictionary<string, string>(extra ?? new Dictionary<string, string>()) { ["Identity:RateLimitPerMinute"] = "1000" };
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: settings,
            configureServices: configureServices);
        return new Rig(host, connectionString);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await BodyAsync(response)).GetProperty("code").GetString());
    }

    private sealed record Tree(Guid Space, Guid Root);

    private static async Task<List<string>> NamesAsync(HttpClient client, Guid folder)
    {
        var response = await client.GetAsync($"/api/nodes/{folder}/children");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Names(await BodyAsync(response));
    }

    private static List<string> Names(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToList();

    private static string? Cursor(JsonElement page) => page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;

    private static void AssertHidden(JsonElement segment)
    {
        Assert.True(segment.TryGetProperty("hidden", out var hidden) && hidden.GetBoolean(), segment.ToString());
        Assert.Equal(["hidden"], segment.EnumerateObject().Select(p => p.Name));
    }

    // Escenario: los hijos sin permiso de lectura no aparecen
    [Theory]
    [InlineData("deny")]
    [InlineData("inheritance")]
    [InlineData("group")]
    [InlineData("token")]
    public async Task Children_without_read_are_not_listed(string way)
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var fotos = await rig.FolderAsync(tree.Root, "Fotos");
        var hidden = await rig.FolderAsync(fotos, "Privado");
        await rig.FolderAsync(fotos, "Recetas");

        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        if (way == "group")
            principal = new AcePrincipal(AcePrincipalType.Group, await rig.GroupAsync("Familia", pablo));
        await rig.GrantAsync(tree, fotos, principal, Actions.Read);
        if (way == "inheritance")
            Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(luciaBearer).PutAsJsonAsync($"/api/nodes/{hidden}/acl/inheritance", new { inherit = false })).StatusCode);
        else
            await rig.GrantAsync(tree, hidden, principal, Actions.None, Actions.Read);
        var bearer = way == "token" ? (await rig.TokenAsync(pablo, fotos)).Bearer : pabloBearer;

        Assert.Equal(["Recetas"], await NamesAsync(rig.Client(bearer), fotos));
        Assert.Equal(["Privado", "Recetas"], await NamesAsync(rig.Client(luciaBearer), fotos));
    }

    // Escenario: la Sesión Device solo ve lo legible de su raíz, y la ruta por encima de ella queda oculta
    [Fact]
    public async Task A_Device_session_gets_its_listing_filtered_and_the_path_above_its_root_hidden()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var device = Guid.NewGuid();
        var tree = await rig.SeedSpaceAsync(lucia);
        var deviceRoot = await rig.DeviceRootAsync(tree.Root, "Móvil", device);
        var camera = await rig.FolderAsync(deviceRoot, "Camera");
        var secret = await rig.FolderAsync(deviceRoot, "Secret");
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, tree.Root, principal, Actions.Read);
        await rig.GrantAsync(tree, secret, principal, Actions.None, Actions.Read);
        var client = rig.Client(await rig.Host.MintAsync("device", userId: pablo, deviceId: device));

        Assert.Equal(["Camera"], await NamesAsync(client, deviceRoot));
        var view = await BodyAsync(await client.GetAsync($"/api/nodes/{camera}"));
        var path = view.GetProperty("path").EnumerateArray().ToList();
        Assert.Equal(3, path.Count);
        AssertHidden(path[0]);
        Assert.Equal(["Móvil", "Camera"], path.Skip(1).Select(p => p.GetProperty("name").GetString()));
    }

    // Escenario: la superadmin y el admin asignado ven todos los hijos
    [Theory]
    [InlineData("superadmin")]
    [InlineData("admin")]
    public async Task A_superadmin_and_an_assigned_admin_list_everything_and_the_superadmin_access_is_audited_once(string role)
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var (actor, actorBearer) = await rig.UserAsync("ana", role);
        var tree = await rig.SeedSpaceAsync(lucia);
        var fotos = await rig.FolderAsync(tree.Root, "Fotos");
        var hidden = await rig.FolderAsync(fotos, "Privado");
        await rig.GrantAsync(tree, hidden, new AcePrincipal(AcePrincipalType.User, actor), Actions.None, Actions.Read);
        if (role == "admin")
            Assert.True((await rig.Client(rootBearer).PutAsync($"/api/admin/admins/{actor}/assignments/spaces/{tree.Space}", null)).IsSuccessStatusCode);

        Assert.Equal(["Privado"], await NamesAsync(rig.Client(actorBearer), fotos));

        if (role == "superadmin")
        {
            var entry = Assert.Single(await rig.AuditAsync("storage.superadmin.access"));
            Assert.Equal((actor, (Guid?)fotos, "Succeeded"), (entry.PrincipalId, entry.NodeId, entry.Outcome));
            Assert.Equal("read", Details(entry).GetProperty("data").GetProperty("action").GetString());
        }
    }

    // Escenario: la ruta de migas se recorta en los antepasados sin lectura
    [Fact]
    public async Task The_breadcrumbs_hide_the_ancestors_without_read_and_the_parent_id()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        var year = await rig.FolderAsync(viajes, "2024");
        await rig.GrantAsync(tree, year, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read);

        var response = await rig.Client(pabloBearer).GetAsync($"/api/nodes/{year}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var view = await BodyAsync(response);
        var path = view.GetProperty("path").EnumerateArray().ToList();
        Assert.Equal(2, path.Count);
        AssertHidden(path[0]);
        Assert.Equal((year, "2024"), (path[1].GetProperty("id").GetGuid(), path[1].GetProperty("name").GetString()));
        Assert.True(!view.TryGetProperty("parentId", out var parent) || parent.ValueKind == JsonValueKind.Null);
        Assert.DoesNotContain("Viajes", text);
        Assert.DoesNotContain(viajes.ToString(), text);
        Assert.Equal(3, (await BodyAsync(await rig.Client(luciaBearer).GetAsync($"/api/nodes/{year}"))).GetProperty("path").GetArrayLength());
    }

    // Escenario: página incompleta por el filtrado
    [Fact]
    public async Task A_page_left_short_by_the_filtering_carries_a_cursor_that_goes_on_from_the_last_child_examined()
    {
        await using var rig = await StartAsync(new Dictionary<string, string> { ["Storage:ListFilterMaxScan"] = "500" });
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var fotos = await rig.FolderAsync(tree.Root, "Fotos");
        var names = Enumerable.Range(0, 800).Select(i => $"f{i:D3}").ToArray();
        var children = await rig.AddAsync(fotos, NodeKind.Folder, null, names);
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, fotos, principal, Actions.Read);
        foreach (var child in children.Take(795))
            await rig.GrantAsync(tree, child, principal, Actions.None, Actions.Read);
        var client = rig.Client(pabloBearer);

        var first = await BodyAsync(await client.GetAsync($"/api/nodes/{fotos}/children?limit=100"));
        Assert.Empty(Names(first));
        var cursor = Cursor(first);
        Assert.NotNull(cursor);
        var second = await BodyAsync(await client.GetAsync($"/api/nodes/{fotos}/children?limit=100&cursor={Uri.EscapeDataString(cursor)}"));

        Assert.Equal(names[795..], Names(second));
        Assert.Null(Cursor(second));
    }

    // Escenario: el cursor no revela nombres y solo sirve a quien lo recibió
    [Fact]
    public async Task The_cursor_shows_no_name_and_is_rejected_if_tampered_with_or_used_by_another_user()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var fotos = await rig.FolderAsync(tree.Root, "Fotos");
        await rig.FolderAsync(fotos, "Album-2023");
        var hidden = await rig.FolderAsync(fotos, "Privado-2024");
        await rig.FolderAsync(fotos, "Recetas");
        var principal = new AcePrincipal(AcePrincipalType.User, pablo);
        await rig.GrantAsync(tree, fotos, principal, Actions.Read);
        await rig.GrantAsync(tree, hidden, principal, Actions.None, Actions.Read);
        var client = rig.Client(pabloBearer);

        var cursor = Cursor(await BodyAsync(await client.GetAsync($"/api/nodes/{fotos}/children?limit=1")));
        Assert.NotNull(cursor);
        var padded = cursor.Replace('-', '+').Replace('_', '/').PadRight((cursor.Length + 3) / 4 * 4, '=');
        var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        Assert.DoesNotContain("ALBUM", decoded, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRIVADO", decoded, StringComparison.OrdinalIgnoreCase);

        var tampered = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];
        await AssertCodeAsync(await client.GetAsync($"/api/nodes/{fotos}/children?limit=1&cursor={tampered}"), HttpStatusCode.BadRequest, "invalid_cursor");
        await AssertCodeAsync(await rig.Client(luciaBearer).GetAsync($"/api/nodes/{fotos}/children?limit=1&cursor={cursor}"), HttpStatusCode.BadRequest, "invalid_cursor");
        Assert.Equal(["Recetas"], Names(await BodyAsync(await client.GetAsync($"/api/nodes/{fotos}/children?limit=1&cursor={cursor}"))));
    }

    // Escenario: la ruta original de la papelera no nombra los antepasados sin lectura
    [Fact]
    public async Task The_original_path_of_a_trash_entry_does_not_name_the_ancestors_without_read()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedSpaceAsync(lucia);
        var viajes = await rig.FolderAsync(tree.Root, "Viajes");
        var year = await rig.FolderAsync(viajes, "2024");
        var photo = await rig.FileAsync(year, "foto.jpg");
        await rig.GrantAsync(tree, year, new AcePrincipal(AcePrincipalType.User, pablo), Actions.Read);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client(luciaBearer).DeleteAsync($"/api/nodes/{photo}")).StatusCode);

        var response = await rig.Client(pabloBearer).GetAsync($"/api/spaces/{tree.Space}/trash");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single((await BodyAsync(response)).GetProperty("items").EnumerateArray());
        Assert.Equal("/…/2024/foto.jpg", entry.GetProperty("originalPath").GetString());
        Assert.DoesNotContain("Viajes", await response.Content.ReadAsStringAsync());
    }
}
