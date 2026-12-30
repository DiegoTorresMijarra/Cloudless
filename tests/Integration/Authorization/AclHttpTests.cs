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

/// <summary>
/// Issue 0084: the ACL of a Node over HTTP, real PostgreSQL and the real Host (ADR-0017, integration layer). Users are real Identity rows,
/// the Space and its Nodes are real Storage rows and the ACEs are real rows put through the repository; each test has its own database.
/// </summary>
public sealed class AclHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed record Tree(Guid Space, Guid Root, Guid Fotos, Guid File, Guid Viejo);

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
            var user = User.Create(DeviceCloud.Identity.Domain.UserId.New(), UserName.Create(name), $"Display {name}", role == "user" ? GlobalRole.User : GlobalRole.Superadmin, null, now);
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
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), new DeviceCloud.Identity.Domain.UserId(owner), TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                    TokenScope.Create([node], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            return (owner, generated.Secret);
        }

        public async Task<Tree> SeedTreeAsync(Guid owner, string spaceName = "Lucía")
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var now = DateTimeOffset.UtcNow;
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(spaceName), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, now);
            await sp.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            var nodes = sp.GetRequiredService<INodeRepository>();
            var unit = sp.GetRequiredService<IStorageUnitOfWork>();

            async Task<Node> AddAsync(Node parent, string name, NodeKind kind) =>
                await unit.ExecuteAsync(async ct =>
                {
                    var locked = await nodes.LockParentForInsertAsync(parent.Id, ct) ?? throw new InvalidOperationException("no parent");
                    var ancestors = (await nodes.GetAncestorsAsync(locked.Id, ct)).Skip(1).Select(a => a.Node).ToList();
                    var child = Node.CreateChild(NodeId.New(), kind, NodeName.Create(name), locked, ancestors, 128, null, now);
                    await nodes.AddAsync(child, ct);
                    return child;
                }, CancellationToken.None);

            var fotos = await AddAsync(root, "Fotos", NodeKind.Folder);
            var file = await AddAsync(fotos, "a.jpg", NodeKind.File);
            var viejo = await AddAsync(root, "Viejo", NodeKind.Folder);
            await ExecuteAsync($"UPDATE storage.nodes SET \"State\" = 'Trashed' WHERE \"Id\" = '{viejo.Id.Value}'");
            return new Tree(space.Id.Value, root.Id.Value, fotos.Id.Value, file.Id.Value, viejo.Id.Value);
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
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

    private async Task<Rig> StartAsync()
    {
        var database = $"acl_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        return new Rig(host, connectionString);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid node, string type, Guid principal, string[] allow, string[]? deny = null) =>
        client.PutAsJsonAsync($"/api/nodes/{node}/acl/entries/{type}/{principal}", new { allow, deny = deny ?? [] });

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    // Escenario: la propietaria comparte con un grupo; el efecto es inmediato y se audita
    [Fact]
    public async Task The_owner_shares_with_a_group_which_takes_effect_at_once_and_is_audited_and_the_removal_revokes_it()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        var group = await rig.GroupAsync("Familia", pablo);
        var owner = rig.Client(luciaBearer);
        var pabloClient = rig.Client(pabloBearer);
        await AssertCodeAsync(await pabloClient.GetAsync($"/api/nodes/{tree.File}/versions"), HttpStatusCode.NotFound, "node_not_found");

        var put = await PutAsync(owner, tree.Fotos, "group", group, ["read", "history"]);

        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        Assert.Equal(1, (await BodyAsync(put)).GetProperty("version").GetInt64());
        Assert.NotNull(put.Headers.ETag);
        var set = Assert.Single(await rig.AuditAsync("authorization.ace.set"));
        Assert.Equal(tree.Fotos, set.NodeId);
        Assert.Equal(lucia, set.PrincipalId);
        Assert.Equal(HttpStatusCode.OK, (await pabloClient.GetAsync($"/api/nodes/{tree.File}/versions")).StatusCode);

        var again = await PutAsync(owner, tree.Fotos, "group", group, ["read"]);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(2, (await BodyAsync(again)).GetProperty("version").GetInt64());

        var removed = await owner.DeleteAsync($"/api/nodes/{tree.Fotos}/acl/entries/group/{group}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(3, (await BodyAsync(removed)).GetProperty("version").GetInt64());
        Assert.Single(await rig.AuditAsync("authorization.ace.removed"));
        await AssertCodeAsync(await pabloClient.GetAsync($"/api/nodes/{tree.File}/versions"), HttpStatusCode.NotFound, "node_not_found");
    }

    // Escenario: Q60, la propietaria comparte con un grupo del que es miembro
    [Fact]
    public async Task The_owner_may_share_with_a_group_they_belong_to_in_their_own_Space()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);
        var group = await rig.GroupAsync("Familia", lucia);

        var put = await PutAsync(rig.Client(luciaBearer), tree.Fotos, "group", group, ["read"]);

        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
    }

    // Escenario: compartición limitada
    [Fact]
    public async Task A_limited_share_cannot_grant_more_than_the_actor_has_and_leaves_the_ACL_unchanged()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (ana, _) = await rig.UserAsync("ana");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.Share);
        var client = rig.Client(pabloBearer);

        var response = await PutAsync(client, tree.Fotos, "user", ana, ["read", "write"]);

        await AssertCodeAsync(response, HttpStatusCode.Forbidden, "share_exceeds_own_permissions");
        Assert.Contains("write", (await BodyAsync(response)).GetProperty("excessActions").EnumerateArray().Select(e => e.GetString()));
        var denied = Assert.Single(await rig.AuditAsync("authorization.access.denied"));
        Assert.Equal("share_exceeds_own_permissions", Details(denied).GetProperty("data").GetProperty("reason").GetString());
        var acl = await BodyAsync(await client.GetAsync($"/api/nodes/{tree.Fotos}/acl"));
        Assert.Equal(1, acl.GetProperty("entries").GetArrayLength());
    }

    // Escenario: nadie modifica su propio acceso
    [Fact]
    public async Task Nobody_changes_their_own_access_directly_or_through_a_group()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (root, rootBearer) = await rig.UserAsync("root", "superadmin");
        var tree = await rig.SeedTreeAsync(lucia);
        var group = await rig.GroupAsync("Familia", pablo);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.Share);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.Group(group), Actions.Read);

        await AssertCodeAsync(await PutAsync(rig.Client(pabloBearer), tree.Fotos, "group", group, ["read"]), HttpStatusCode.Forbidden, "ace_affects_self");
        await AssertCodeAsync(await PutAsync(rig.Client(pabloBearer), tree.Fotos, "user", pablo, ["read"]), HttpStatusCode.Forbidden, "ace_affects_self");
        await AssertCodeAsync(await PutAsync(rig.Client(rootBearer), tree.Fotos, "user", root, ["read"]), HttpStatusCode.Forbidden, "ace_affects_self");
        Assert.Equal(2, await CountAcesAsync(rig, tree.Fotos));
    }

    private static async Task<int> CountAcesAsync(Rig rig, Guid node)
    {
        await using var scope = rig.Host.Factory.Services.CreateAsyncScope();
        var acl = await scope.ServiceProvider.GetRequiredService<INodeAclRepository>().GetAsync(node, CancellationToken.None);
        return acl?.Aces.Count ?? 0;
    }

    // Escenario: sin share, también en un Nodo en la papelera (el permiso va antes que el estado)
    [Fact]
    public async Task Without_share_the_answer_is_node_action_denied_even_for_a_trashed_Node()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (ana, _) = await rig.UserAsync("ana");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read);
        var client = rig.Client(pabloBearer);

        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", ana, ["read"]), HttpStatusCode.Forbidden, "node_action_denied");
        await AssertCodeAsync(await PutAsync(client, tree.Viejo, "user", ana, ["read"]), HttpStatusCode.NotFound, "node_not_found"); // no read on Viejo
        await AssertCodeAsync(await client.GetAsync($"/api/nodes/{tree.Fotos}/acl"), HttpStatusCode.Forbidden, "node_action_denied");
        Assert.Equal(3, (await rig.AuditAsync("authorization.access.denied")).Count);
    }

    // Escenario: un Token no gestiona ACL
    [Fact]
    public async Task A_Token_is_refused_with_interactive_session_required()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);
        var client = rig.Client(secret);

        await AssertCodeAsync(await client.GetAsync($"/api/nodes/{tree.Fotos}/acl"), HttpStatusCode.Forbidden, "interactive_session_required");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", Guid.NewGuid(), ["read"]), HttpStatusCode.Forbidden, "interactive_session_required");
        await AssertCodeAsync(await client.GetAsync("/api/acl/templates"), HttpStatusCode.Forbidden, "interactive_session_required");
    }

    // Escenario: validaciones
    [Fact]
    public async Task Invalid_requests_are_answered_with_their_exact_code()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (inactive, _) = await rig.UserAsync("baja", deactivated: true);
        var (ana, _) = await rig.UserAsync("ana");
        var tree = await rig.SeedTreeAsync(lucia);
        var client = rig.Client(luciaBearer);

        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", ana, ["read"], ["read"]), HttpStatusCode.BadRequest, "conflicting_flags");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", ana, []), HttpStatusCode.BadRequest, "empty_ace");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", ana, ["fly"]), HttpStatusCode.BadRequest, "invalid_action");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "robot", ana, ["read"]), HttpStatusCode.BadRequest, "invalid_principal_type");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", inactive, ["read"]), HttpStatusCode.Conflict, "principal_not_active");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "user", Guid.NewGuid(), ["read"]), HttpStatusCode.NotFound, "principal_not_found");
        await AssertCodeAsync(await PutAsync(client, tree.Fotos, "group", Guid.NewGuid(), ["read"]), HttpStatusCode.NotFound, "principal_not_found");
        await AssertCodeAsync(await PutAsync(client, tree.Viejo, "user", ana, ["read"]), HttpStatusCode.Conflict, "node_in_trash");
        await AssertCodeAsync(await PutAsync(client, Guid.NewGuid(), "user", ana, ["read"]), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await client.DeleteAsync($"/api/nodes/{tree.Fotos}/acl/entries/user/{ana}"), HttpStatusCode.NotFound, "ace_not_found");
        Assert.Equal(0, await CountAcesAsync(rig, tree.Fotos));
    }

    [Fact]
    public async Task The_templates_are_listed_with_their_actions()
    {
        await using var rig = await StartAsync();
        var (_, bearer) = await rig.UserAsync("lucia");

        var body = await BodyAsync(await rig.Client(bearer).GetAsync("/api/acl/templates"));

        Assert.Equal(["reader", "editor", "manager"], body.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.Contains("history", body[0].GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
    }

    // Escenario: la lista de heredadas respeta la visibilidad (7.7)
    [Fact]
    public async Task The_inherited_list_hides_the_name_and_id_of_ancestors_the_actor_cannot_read()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (ana, _) = await rig.UserAsync("ana");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.User(ana), Actions.Read);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.Share);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(ana), Actions.Read);

        var owner = await BodyAsync(await rig.Client(luciaBearer).GetAsync($"/api/nodes/{tree.Fotos}/acl"));
        var restricted = await BodyAsync(await rig.Client(pabloBearer).GetAsync($"/api/nodes/{tree.Fotos}/acl"));

        Assert.Equal(2, owner.GetProperty("entries").GetArrayLength());
        var visible = Assert.Single(owner.GetProperty("inherited").EnumerateArray());
        Assert.Equal(tree.Root, visible.GetProperty("nodeId").GetGuid());
        Assert.Equal("Lucía", visible.GetProperty("name").GetString());
        var hidden = Assert.Single(restricted.GetProperty("inherited").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("nodeId").ValueKind);
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("name").ValueKind);
    }

    // Issue 0087. Escenario: el directorio lista usuarios activos y grupos, y un Token no lo consulta
    [Fact]
    public async Task The_directory_finds_active_users_and_groups_and_refuses_a_Token()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        await rig.UserAsync("pedro", deactivated: true);
        var group = await rig.GroupAsync("Familia", pablo);
        var tree = await rig.SeedTreeAsync(lucia);
        var client = rig.Client(luciaBearer);

        var users = await BodyAsync(await client.GetAsync("/api/directory/principals?q=PAB&type=user"));
        var groups = await BodyAsync(await client.GetAsync("/api/directory/principals?q=fam&type=group"));

        Assert.Equal(["pablo"], users.EnumerateArray().Select(h => h.GetProperty("name").GetString()));
        Assert.Equal("Display pablo", users[0].GetProperty("displayName").GetString());
        Assert.Equal(group, groups[0].GetProperty("id").GetGuid());
        Assert.Equal("group", groups[0].GetProperty("type").GetString());
        await AssertCodeAsync(await client.GetAsync("/api/directory/principals?type=device"), HttpStatusCode.BadRequest, "invalid_principal_type");
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);
        await AssertCodeAsync(await rig.Client(secret).GetAsync("/api/directory/principals"), HttpStatusCode.Forbidden, "interactive_session_required");
    }

    // Issue 0087. Escenario: lo compartido conmigo, directo o por grupo, paginado y sin lo que esta en la papelera
    [Fact]
    public async Task Shared_with_me_lists_individual_and_group_shares_with_pages_and_hides_trash()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var group = await rig.GroupAsync("Familia", pablo);
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.History);
        await rig.GrantAsync(tree, tree.File, AcePrincipal.Group(group), Actions.Read);
        await rig.GrantAsync(tree, tree.Viejo, AcePrincipal.User(pablo), Actions.Read);
        var client = rig.Client(pabloBearer);

        var first = await BodyAsync(await client.GetAsync("/api/me/shared?limit=1"));
        var cursor = first.GetProperty("nextCursor").GetString();
        var all = await BodyAsync(await client.GetAsync("/api/me/shared"));

        Assert.NotNull(cursor);
        var items = all.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, all.GetProperty("nextCursor").ValueKind);
        Assert.Equal(new[] { tree.Fotos, tree.File }.Order(), items.Select(i => i.GetProperty("nodeId").GetGuid()).Order());
        var fotos = items.Single(i => i.GetProperty("nodeId").GetGuid() == tree.Fotos);
        Assert.Equal(tree.Space, fotos.GetProperty("spaceId").GetGuid());
        Assert.Equal("Fotos", fotos.GetProperty("name").GetString());
        Assert.Equal("folder", fotos.GetProperty("kind").GetString());
        Assert.Equal("user", fotos.GetProperty("via").GetProperty("type").GetString());
        Assert.Equal(["history", "read"], fotos.GetProperty("actions").EnumerateArray().Select(a => a.GetString()!).Order());
        var file = items.Single(i => i.GetProperty("nodeId").GetGuid() == tree.File);
        Assert.Equal("group", file.GetProperty("via").GetProperty("type").GetString());
        Assert.Equal("Familia", file.GetProperty("via").GetProperty("name").GetString());
        var second = await BodyAsync(await client.GetAsync($"/api/me/shared?limit=1&cursor={cursor}"));
        Assert.NotEqual(
            first.GetProperty("items")[0].GetProperty("nodeId").GetGuid(), second.GetProperty("items")[0].GetProperty("nodeId").GetGuid());
        await AssertCodeAsync(await client.GetAsync("/api/me/shared?cursor=zzz"), HttpStatusCode.BadRequest, "invalid_cursor");
    }

    // Issue 0087. Escenario: un Token no lista lo compartido
    [Fact]
    public async Task A_Token_cannot_list_what_is_shared_with_the_user()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);

        await AssertCodeAsync(await rig.Client(secret).GetAsync("/api/me/shared"), HttpStatusCode.Forbidden, "interactive_session_required");
    }

    // ---- Issue 0088: scopes validated when a Token is issued ----

    private static Task<HttpResponseMessage> IssueTokenAsync(HttpClient client, string node, params string[] actions) =>
        client.PostAsJsonAsync("/api/tokens", new
        {
            name = "asistente", kind = "api_key", scopeNodeIds = new[] { node }, scopeActions = actions, expiresAt = DateTimeOffset.UtcNow.AddDays(30),
        });

    private static async Task<long> CountTokensAsync(Rig rig)
    {
        await using var scope = rig.Host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>().Set<Token>().LongCountAsync();
    }

    // Escenario: la propietaria emite un Token sobre su carpeta
    [Fact]
    public async Task The_owner_issues_a_Token_over_her_folder()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);

        var response = await IssueTokenAsync(rig.Client(luciaBearer), tree.Fotos.ToString(), "read");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await CountTokensAsync(rig));
    }

    // Escenario: permiso denegado sin token.issue
    [Fact]
    public async Task Without_token_issue_the_issuance_is_node_action_denied_with_the_Node_id_audited_and_no_Token_is_created()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read);

        var response = await IssueTokenAsync(rig.Client(pabloBearer), tree.Fotos.ToString(), "read");

        await AssertCodeAsync(response, HttpStatusCode.Forbidden, "node_action_denied");
        Assert.Equal(tree.Fotos, (await BodyAsync(response)).GetProperty("nodeId").GetGuid());
        Assert.Equal(0, await CountTokensAsync(rig));
        var denied = Assert.Single(await rig.AuditAsync("identity.access.denied"));
        Assert.Equal(pablo, denied.PrincipalId);
        Assert.Equal("token.issue", Details(denied).GetProperty("data").GetProperty("operation").GetString());
        Assert.Equal("node_action_denied", Details(denied).GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal(tree.Fotos, Details(denied).GetProperty("targetId").GetGuid());
        Assert.Empty(await rig.AuditAsync("identity.token.issued"));
    }

    // Escenario: Nodo inexistente o en la papelera
    [Fact]
    public async Task A_non_existent_or_trashed_Node_is_invalid_scope_with_its_id_and_no_Token_is_created()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);
        var client = rig.Client(luciaBearer);
        var unknown = Guid.NewGuid();

        var missing = await IssueTokenAsync(client, unknown.ToString(), "read");
        var trashed = await IssueTokenAsync(client, tree.Viejo.ToString(), "read");

        await AssertCodeAsync(missing, HttpStatusCode.BadRequest, "invalid_scope");
        Assert.Equal(unknown, (await BodyAsync(missing)).GetProperty("nodeId").GetGuid());
        await AssertCodeAsync(trashed, HttpStatusCode.BadRequest, "invalid_scope");
        Assert.Equal(tree.Viejo, (await BodyAsync(trashed)).GetProperty("nodeId").GetGuid());
        Assert.Equal(0, await CountTokensAsync(rig));
    }

    // Escenario: el Token no supera al emisor aunque pida más acciones
    [Fact]
    public async Task A_Token_asking_for_more_actions_than_the_issuer_holds_is_issued_but_the_intersection_denies_the_extra_use()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.TokenIssue);

        var issued = await IssueTokenAsync(rig.Client(pabloBearer), tree.Fotos.ToString(), "read", "write");
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var secret = (await BodyAsync(issued)).GetProperty("token").GetString()!;
        var use = await rig.Client(secret).PostAsJsonAsync($"/api/nodes/{tree.Fotos}/folders", new { name = "Nueva" });

        await AssertCodeAsync(use, HttpStatusCode.Forbidden, "node_action_denied");
    }

    // ---- issue 0085: cortar y restaurar la herencia ----

    private static Task<HttpResponseMessage> InheritAsync(HttpClient client, Guid node, bool inherit) =>
        client.PutAsJsonAsync($"/api/nodes/{node}/acl/inheritance", new { inherit });

    private static async Task<Guid> CreateFolderAsync(HttpClient client, Guid parent, string name)
    {
        var response = await client.PostAsJsonAsync($"/api/nodes/{parent}/folders", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<HttpStatusCode> ReadFileAsync(HttpClient client, Guid file) => (await client.GetAsync($"/api/nodes/{file}/versions")).StatusCode;

    // Escenario: cortar la herencia deja fuera las ACE de los ancestros; la propietaria no se ve afectada
    [Fact]
    public async Task Cutting_the_inheritance_leaves_out_the_ACEs_of_the_ancestors_audits_it_and_the_view_shows_the_mark()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.User(pablo), Actions.Read | Actions.History);
        var owner = rig.Client(luciaBearer);
        var pabloClient = rig.Client(pabloBearer);
        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(pabloClient, tree.File));

        var cut = await InheritAsync(owner, tree.Fotos, false);

        Assert.Equal(HttpStatusCode.NoContent, cut.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await ReadFileAsync(pabloClient, tree.File));
        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(owner, tree.File));
        var entry = Assert.Single(await rig.AuditAsync("authorization.inheritance.cut"));
        Assert.Equal(tree.Fotos, entry.NodeId);
        Assert.Equal(lucia, entry.PrincipalId);
        var view = await BodyAsync(await owner.GetAsync($"/api/nodes/{tree.Fotos}/acl"));
        Assert.True(view.GetProperty("inheritanceCut").GetBoolean());
        Assert.Equal(tree.Fotos, view.GetProperty("inheritanceStopsAt").GetGuid());
        Assert.Equal(0, view.GetProperty("inherited").GetArrayLength());
        Assert.Equal(1, view.GetProperty("version").GetInt64());
    }

    // Escenario: las ACE propias de la carpeta marcada siguen aplicando
    [Fact]
    public async Task The_own_ACEs_of_the_marked_folder_still_apply()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.History);

        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(rig.Client(luciaBearer), tree.Fotos, false)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(rig.Client(pabloBearer), tree.File));
    }

    // Escenario: restaurar la herencia es idempotente y devuelve el acceso heredado
    [Fact]
    public async Task Restoring_the_inheritance_gives_the_inherited_access_back_and_both_directions_are_idempotent()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.User(pablo), Actions.Read | Actions.History);
        var owner = rig.Client(luciaBearer);
        var pabloClient = rig.Client(pabloBearer);
        await InheritAsync(owner, tree.Fotos, false);
        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(owner, tree.Fotos, false)).StatusCode);
        Assert.Single(await rig.AuditAsync("authorization.inheritance.cut"));

        var restored = await InheritAsync(owner, tree.Fotos, true);

        Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(owner, tree.Fotos, true)).StatusCode);
        Assert.Single(await rig.AuditAsync("authorization.inheritance.restored"));
        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(pabloClient, tree.File));
        var view = await BodyAsync(await owner.GetAsync($"/api/nodes/{tree.Fotos}/acl"));
        Assert.False(view.GetProperty("inheritanceCut").GetBoolean());
        Assert.Equal(1, view.GetProperty("inherited").GetArrayLength());
    }

    // Escenario: la marca viaja con el Nodo al moverlo y un Nodo movido dentro de una carpeta marcada pierde lo heredado
    [Fact]
    public async Task The_mark_travels_with_the_folder_on_move_and_a_Node_moved_into_a_marked_folder_loses_the_inherited_access()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.User(pablo), Actions.Read | Actions.History);
        var owner = rig.Client(luciaBearer);
        var pabloClient = rig.Client(pabloBearer);
        var privado = await CreateFolderAsync(owner, tree.Root, "Privado");
        var archivo = await CreateFolderAsync(owner, tree.Root, "Archivo");
        await InheritAsync(owner, privado, false);
        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(pabloClient, tree.File));

        var intoMarked = await owner.PatchAsJsonAsync($"/api/nodes/{tree.File}", new { parentId = privado });
        Assert.Equal(HttpStatusCode.NoContent, intoMarked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await ReadFileAsync(pabloClient, tree.File));

        var moved = await owner.PatchAsJsonAsync($"/api/nodes/{privado}", new { parentId = archivo });
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        var view = await BodyAsync(await owner.GetAsync($"/api/nodes/{privado}/acl"));
        Assert.True(view.GetProperty("inheritanceCut").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, await ReadFileAsync(pabloClient, tree.File));
        Assert.Equal(HttpStatusCode.OK, await ReadFileAsync(owner, tree.File));
    }

    // Escenario: restaurar sin exceder los permisos propios (Q63)
    [Fact]
    public async Task Q63_restoring_cannot_expose_more_than_the_actor_has_and_the_mark_is_kept()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        var familia = await rig.GroupAsync("Familia", pablo);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.Group(familia), Actions.Write);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read | Actions.Share);
        var client = rig.Client(pabloBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(client, tree.Fotos, false)).StatusCode);

        var response = await InheritAsync(client, tree.Fotos, true);

        await AssertCodeAsync(response, HttpStatusCode.Forbidden, "share_exceeds_own_permissions");
        Assert.Contains("write", (await BodyAsync(response)).GetProperty("excessActions").EnumerateArray().Select(e => e.GetString()));
        var view = await BodyAsync(await client.GetAsync($"/api/nodes/{tree.Fotos}/acl"));
        Assert.True(view.GetProperty("inheritanceCut").GetBoolean());
        Assert.Empty(await rig.AuditAsync("authorization.inheritance.restored"));
        Assert.Single(await rig.AuditAsync("authorization.access.denied"));
    }

    // Escenario: sin share, y los errores exactos
    [Fact]
    public async Task Without_share_it_is_denied_and_audited_and_the_other_errors_have_their_exact_code()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        var owner = rig.Client(luciaBearer);

        await AssertCodeAsync(await InheritAsync(rig.Client(pabloBearer), tree.Fotos, false), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await InheritAsync(rig.Client(pabloBearer), tree.Viejo, false), HttpStatusCode.NotFound, "node_not_found");
        Assert.Equal(2, (await rig.AuditAsync("authorization.access.denied")).Sum(e => e.RepeatCount));
        await AssertCodeAsync(await InheritAsync(owner, tree.File, false), HttpStatusCode.BadRequest, "not_a_folder");
        await AssertCodeAsync(await InheritAsync(owner, tree.Root, false), HttpStatusCode.BadRequest, "inheritance_not_applicable");
        await AssertCodeAsync(await InheritAsync(owner, tree.Viejo, false), HttpStatusCode.Conflict, "node_in_trash");
        await AssertCodeAsync(await InheritAsync(owner, Guid.NewGuid(), false), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await owner.PutAsJsonAsync($"/api/nodes/{tree.Fotos}/acl/inheritance", new { }), HttpStatusCode.BadRequest, "invalid_request");
        Assert.Empty(await rig.AuditAsync("authorization.inheritance.cut"));
    }

    // Escenario: un Token no gestiona la herencia; el superadmin en un Espacio ajeno deja traza
    [Fact]
    public async Task A_Token_is_refused_and_the_superadmin_in_a_foreign_Space_is_audited()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var tree = await rig.SeedTreeAsync(lucia);
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);

        await AssertCodeAsync(await InheritAsync(rig.Client(secret), tree.Fotos, false), HttpStatusCode.Forbidden, "interactive_session_required");
        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(rig.Client(rootBearer), tree.Fotos, false)).StatusCode);

        var entry = Assert.Single(await rig.AuditAsync("authorization.superadmin.access"));
        Assert.Equal("set_inheritance", Details(entry).GetProperty("data").GetProperty("operation").GetString());
    }

    // ---- issue 0086: explain the effective permissions and «my permissions» ----

    private static Task<HttpResponseMessage> ExplainAsync(HttpClient client, Guid node, string? type = null, Guid? principal = null) =>
        client.GetAsync($"/api/nodes/{node}/permissions" + (type is null ? "" : $"?principalType={type}&principalId={principal}"));

    private static string ReasonOf(JsonElement body, string action) =>
        body.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("action").GetString() == action).GetProperty("reason").GetString()!;

    // Escenario: un miembro de grupo explicado; Escenario: el propietario con Deny read
    [Fact]
    public async Task The_owner_explains_a_group_member_and_herself_and_the_body_has_the_documented_shape()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        var familia = await rig.GroupAsync("Familia", pablo);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.Group(familia), Actions.Read | Actions.History);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(lucia), Actions.None, Actions.Read);
        var owner = rig.Client(luciaBearer);

        var response = await ExplainAsync(owner, tree.File, "user", pablo);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        Assert.Equal("acl", body.GetProperty("basis").GetString());
        Assert.Equal(tree.Fotos, body.GetProperty("decidingNodeId").GetGuid());
        Assert.Equal("groups", body.GetProperty("decidedBy").GetString());
        Assert.False(body.GetProperty("inheritanceCut").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("inheritanceCutAt").ValueKind);
        Assert.Equal("allowed_by_ace", ReasonOf(body, "read"));
        Assert.Equal("allowed_by_ace", ReasonOf(body, "history"));
        Assert.Equal("not_granted_by_ace", ReasonOf(body, "write"));
        var entry = Assert.Single(body.GetProperty("decidingEntries").EnumerateArray());
        Assert.Equal("Familia", entry.GetProperty("principal").GetProperty("name").GetString());
        Assert.Equal(pablo, body.GetProperty("principal").GetProperty("id").GetGuid());
        Assert.Equal("user", body.GetProperty("principal").GetProperty("type").GetString());

        var self = await BodyAsync(await ExplainAsync(owner, tree.File));
        Assert.Equal("owner", self.GetProperty("basis").GetString());
        Assert.All(self.GetProperty("actions").EnumerateArray(), a => Assert.True(a.GetProperty("allowed").GetBoolean()));
        Assert.Equal("owner", ReasonOf(self, "read"));

        var group = await BodyAsync(await ExplainAsync(owner, tree.File, "group", familia));
        Assert.Equal("group", group.GetProperty("principal").GetProperty("type").GetString());
        Assert.Equal("allowed_by_ace", ReasonOf(group, "read"));
    }

    // Escenario: corte de herencia
    [Fact]
    public async Task An_inheritance_cut_is_explained_with_its_Node()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (pablo, _) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Root, AcePrincipal.User(pablo), Actions.Read);
        var owner = rig.Client(luciaBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await InheritAsync(owner, tree.Fotos, false)).StatusCode);

        var body = await BodyAsync(await ExplainAsync(owner, tree.File, "user", pablo));

        Assert.Equal("none", body.GetProperty("basis").GetString());
        Assert.True(body.GetProperty("inheritanceCut").GetBoolean());
        Assert.Equal(tree.Fotos, body.GetProperty("inheritanceCutAt").GetGuid());
        Assert.All(body.GetProperty("actions").EnumerateArray(), a => Assert.Equal("no_ace", a.GetProperty("reason").GetString()));
    }

    // Escenario: quien no es privilegiado no distingue al admin asignado
    [Fact]
    public async Task An_actor_with_share_sees_the_superadmin_and_the_assigned_admin_as_privileged()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var (root, _) = await rig.UserAsync("root", "superadmin");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Share | Actions.Read);

        var body = await BodyAsync(await ExplainAsync(rig.Client(pabloBearer), tree.File, "user", root));

        Assert.Equal("privileged", body.GetProperty("basis").GetString());
        Assert.Equal("privileged", ReasonOf(body, "read"));
    }

    // Escenario: sin share ni admin
    [Fact]
    public async Task Without_share_or_admin_the_explanation_is_denied_and_audited()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (pablo, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        await rig.GrantAsync(tree, tree.Fotos, AcePrincipal.User(pablo), Actions.Read);

        await AssertCodeAsync(await ExplainAsync(rig.Client(pabloBearer), tree.Fotos), HttpStatusCode.Forbidden, "node_action_denied");

        var entry = Assert.Single(await rig.AuditAsync("authorization.access.denied"));
        Assert.Equal("explain_permissions", Details(entry).GetProperty("data").GetProperty("operation").GetString());
    }

    // Escenarios: Token como principal, usuario inexistente, Nodo inexistente, sesión no interactiva
    [Fact]
    public async Task The_errors_of_the_explanation_have_their_exact_code()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var tree = await rig.SeedTreeAsync(lucia);
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);
        var owner = rig.Client(luciaBearer);

        await AssertCodeAsync(await ExplainAsync(owner, tree.Fotos, "token", Guid.NewGuid()), HttpStatusCode.BadRequest, "invalid_principal_type");
        await AssertCodeAsync(await ExplainAsync(owner, tree.Fotos, "user", Guid.NewGuid()), HttpStatusCode.NotFound, "principal_not_found");
        await AssertCodeAsync(await ExplainAsync(owner, tree.Fotos, "group", Guid.NewGuid()), HttpStatusCode.NotFound, "principal_not_found");
        await AssertCodeAsync(await ExplainAsync(owner, Guid.NewGuid()), HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await ExplainAsync(rig.Client(secret), tree.Fotos), HttpStatusCode.Forbidden, "interactive_session_required");
        Assert.Empty(await rig.AuditAsync("authorization.access.denied"));
    }

    // Escenario: el superadmin en un Espacio ajeno deja traza
    [Fact]
    public async Task The_superadmin_explaining_in_a_foreign_Space_is_audited()
    {
        await using var rig = await StartAsync();
        var (lucia, _) = await rig.UserAsync("lucia");
        var (_, rootBearer) = await rig.UserAsync("root", "superadmin");
        var tree = await rig.SeedTreeAsync(lucia);

        Assert.Equal(HttpStatusCode.OK, (await ExplainAsync(rig.Client(rootBearer), tree.Fotos)).StatusCode);

        var entry = Assert.Single(await rig.AuditAsync("authorization.superadmin.access"));
        Assert.Equal("explain_permissions", Details(entry).GetProperty("data").GetProperty("operation").GetString());
    }

    // Escenario: mis permisos con un Token
    [Fact]
    public async Task My_permissions_of_a_Token_are_its_scope_actions_and_not_found_outside_it()
    {
        await using var rig = await StartAsync();
        var (lucia, luciaBearer) = await rig.UserAsync("lucia");
        var (_, pabloBearer) = await rig.UserAsync("pablo");
        var tree = await rig.SeedTreeAsync(lucia);
        var (_, secret) = await rig.TokenAsync(lucia, tree.Fotos);

        var inScope = await BodyAsync(await rig.Client(secret).GetAsync($"/api/nodes/{tree.File}/permissions/mine"));
        var outside = await rig.Client(secret).GetAsync($"/api/nodes/{tree.Root}/permissions/mine");
        var owner = await BodyAsync(await rig.Client(luciaBearer).GetAsync($"/api/nodes/{tree.Fotos}/permissions/mine"));
        var stranger = await rig.Client(pabloBearer).GetAsync($"/api/nodes/{tree.Fotos}/permissions/mine");

        Assert.Equal(["read"], inScope.GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
        await AssertCodeAsync(outside, HttpStatusCode.NotFound, "node_not_found");
        Assert.Contains("share", owner.GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
        await AssertCodeAsync(stranger, HttpStatusCode.NotFound, "node_not_found");
        await AssertCodeAsync(await rig.Client(luciaBearer).GetAsync($"/api/nodes/{Guid.NewGuid()}/permissions/mine"), HttpStatusCode.NotFound, "node_not_found");
        Assert.Empty(await rig.AuditAsync("authorization.access.denied"));
    }
}
