using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityUserId = DeviceCloud.Identity.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0083: the flat user groups over HTTP, real PostgreSQL and the real Host (ADR-0017, integration layer). Users and ACEs are real rows;
/// each test has its own database.
/// </summary>
public sealed class GroupHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class Rig(OidcTestHost host, string connectionString) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string ConnectionString { get; } = connectionString;

        public HttpClient Client(string bearer)
        {
            var client = Host.SecureClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", bearer);
            return client;
        }

        public async Task<(Guid Id, string Bearer)> UserAsync(string role)
        {
            var id = Guid.NewGuid();
            return (id, await Host.MintAsync("pwa", id, role: role));
        }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public Task<long> CountAsync(string table, string where = "TRUE") =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".{table} WHERE {where}");

        public async Task<List<AuditEntry>> AuditAsync(string action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        }

        /// <summary>Puts a group ACE on a Node of the database, as the real use cases do (one unit of work, locked ACL).</summary>
        public async Task PutGroupAceAsync(Guid group, Guid space, Guid actor)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IAuthorizationUnitOfWork>();
            var acls = scope.ServiceProvider.GetRequiredService<INodeAclRepository>();
            await unitOfWork.ExecuteAsync(async ct =>
            {
                var acl = await acls.LockForUpdateAsync(Guid.NewGuid(), space, ct);
                acl.PutAce(Ace.Create(AcePrincipal.Group(group), NodeActions.Read, NodeActions.None), 256);
                acl.Stamp(actor, DateTimeOffset.UtcNow);
                await acls.SaveAsync(acl, ct);
                return 0;
            }, CancellationToken.None);
        }

        /// <summary>Seeds a member the API refuses to create (the caller itself), straight through the repository.</summary>
        public async Task AddMemberDirectAsync(Guid group, Guid user)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IGroupRepository>().AddMemberAsync(group, user, user, DateTimeOffset.UtcNow, CancellationToken.None);
        }

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync()
    {
        var database = $"groups_{Guid.NewGuid():N}";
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

    private static async Task<Guid> CreateAsync(HttpClient client, string name, Guid? manager = null)
    {
        var response = await client.PostAsJsonAsync("/api/admin/groups", new { name, managedByAdminUserId = manager });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> PutMemberAsync(HttpClient client, Guid group, Guid user) => client.PutAsync($"/api/admin/groups/{group}/members/{user}", null);

    private static Task<HttpResponseMessage> RemoveMemberAsync(HttpClient client, Guid group, Guid user) => client.DeleteAsync($"/api/admin/groups/{group}/members/{user}");

    private static async Task AssertDeniedAsync(Rig rig, HttpResponseMessage response, string code, Guid principal, int expectedDenials)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
        var denied = await rig.AuditAsync("authorization.access.denied");
        Assert.Equal(expectedDenials, denied.Count);
        Assert.All(denied, e =>
        {
            Assert.Equal(principal, e.PrincipalId);
            Assert.Equal("Denied", Details(e).GetProperty("outcome").GetString());
        });
    }

    // Escenario: el superadmin crea el grupo «Familia»
    [Fact]
    public async Task A_superadmin_creates_a_group_which_is_listed_and_audited()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var client = rig.Client(rootBearer);

        var created = await client.PostAsJsonAsync("/api/admin/groups", new { name = "Familia" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await BodyAsync(created);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal("Familia", body.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("managedByAdminUserId").ValueKind);
        var list = await BodyAsync(await client.GetAsync("/api/admin/groups"));
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal((id, "Familia", 0), (item.GetProperty("id").GetGuid(), item.GetProperty("name").GetString(), item.GetProperty("memberCount").GetInt32()));
        Assert.Equal(JsonValueKind.Null, list.GetProperty("nextCursor").ValueKind);
        var audit = Assert.Single(await rig.AuditAsync("authorization.group.created"));
        Assert.Equal(root, audit.PrincipalId);
        Assert.Equal(id, Details(audit).GetProperty("targetId").GetGuid());
    }

    // Escenario: un nombre repetido (sin distinguir mayúsculas) da 409
    [Fact]
    public async Task A_repeated_name_ignoring_case_is_a_409_and_an_invalid_name_a_400()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var client = rig.Client(rootBearer);
        await CreateAsync(client, "Familia");

        var taken = await client.PostAsJsonAsync("/api/admin/groups", new { name = "familia" });
        var invalid = await client.PostAsJsonAsync("/api/admin/groups", new { name = "" });

        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("group_name_taken", await CodeAsync(taken));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("invalid_group_name", await CodeAsync(invalid));
        Assert.Equal(1, await rig.CountAsync("user_groups"));
    }

    // Escenario: un admin crea «Primos» y añade a un usuario asignado
    [Fact]
    public async Task An_admin_creates_a_group_managed_by_it_and_adds_an_assigned_user()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (marta, _) = await rig.UserAsync("user");
        await IdentityHttp.AssignAsync(rig.Host, new IdentityUserId(admin), new IdentityUserId(marta));
        var client = rig.Client(adminBearer);

        var created = await client.PostAsJsonAsync("/api/admin/groups", new { name = "Primos" });
        var group = (await BodyAsync(created)).GetProperty("id").GetGuid();
        var added = await PutMemberAsync(client, group, marta);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(admin, (await BodyAsync(created)).GetProperty("managedByAdminUserId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        var detail = await BodyAsync(await client.GetAsync($"/api/admin/groups/{group}"));
        var member = Assert.Single(detail.GetProperty("members").EnumerateArray());
        Assert.Equal(marta, member.GetProperty("userId").GetGuid());
        Assert.False(string.IsNullOrEmpty(member.GetProperty("userName").GetString()));
        var audit = Assert.Single(await rig.AuditAsync("authorization.group.member_added"));
        Assert.Equal(admin, audit.PrincipalId);
        Assert.Equal(marta, Details(audit).GetProperty("targetId").GetGuid());
        Assert.Equal(group, Details(audit).GetProperty("data").GetProperty("groupId").GetGuid());
    }

    // Escenario: un admin no puede añadir a un usuario que no tiene asignado
    [Fact]
    public async Task An_admin_adding_an_unassigned_user_is_denied_and_audited()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (stranger, _) = await rig.UserAsync("user");
        var client = rig.Client(adminBearer);
        var group = await CreateAsync(client, "Primos");

        var response = await PutMemberAsync(client, group, stranger);

        await AssertDeniedAsync(rig, response, "user_not_manageable", admin, 1);
        Assert.Equal(0, await rig.CountAsync("group_members"));
    }

    // Escenario: un admin no gestiona el grupo del superadmin
    [Fact]
    public async Task An_admin_cannot_rename_a_group_of_the_superadmin()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var group = await CreateAsync(rig.Client(rootBearer), "Familia");

        var response = await rig.Client(adminBearer).PatchAsJsonAsync($"/api/admin/groups/{group}", new { name = "Otro" });

        await AssertDeniedAsync(rig, response, "group_not_manageable", admin, 1);
        Assert.Equal("Familia", await rig.ScalarAsync<string>($"SELECT \"Name\" FROM \"authorization\".user_groups WHERE \"Id\" = '{group}'"));
    }

    // Escenario: un usuario con rol user no gestiona grupos
    [Fact]
    public async Task A_user_role_caller_is_denied_on_creation()
    {
        await using var rig = await StartAsync();
        var (user, userBearer) = await rig.UserAsync("user");

        var response = await rig.Client(userBearer).PostAsJsonAsync("/api/admin/groups", new { name = "Mio" });

        await AssertDeniedAsync(rig, response, "insufficient_role", user, 1);
        Assert.Equal(0, await rig.CountAsync("user_groups"));
    }

    // Escenario: borrar un grupo con 2 ACE exige confirmación y la cascada elimina miembros y ACE
    [Fact]
    public async Task Deleting_a_group_with_ACEs_needs_confirmation_and_the_cascade_removes_members_and_ACEs()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");
        await PutMemberAsync(client, group, marta);
        await rig.PutGroupAceAsync(group, Guid.NewGuid(), root);
        await rig.PutGroupAceAsync(group, Guid.NewGuid(), root);
        Assert.Equal(2, await rig.CountAsync("aces", $"\"GroupId\" = '{group}'"));

        var refused = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/groups/{group}"));

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await BodyAsync(refused);
        Assert.Equal("confirmation_required", problem.GetProperty("code").GetString());
        Assert.Equal(2, problem.GetProperty("aceCount").GetInt32());
        Assert.Equal((1, 1, 2), (await rig.CountAsync("user_groups"), await rig.CountAsync("group_members"), await rig.CountAsync("aces", $"\"GroupId\" = '{group}'")));

        var confirmed = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/admin/groups/{group}") { Content = JsonContent.Create(new { confirm = true }) });

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal((0, 0, 0), (await rig.CountAsync("user_groups"), await rig.CountAsync("group_members"), await rig.CountAsync("aces", $"\"GroupId\" = '{group}'")));
        var audit = Assert.Single(await rig.AuditAsync("authorization.group.deleted"));
        Assert.Equal("2", Details(audit).GetProperty("data").GetProperty("aceCount").GetString());
    }

    // Escenario: un miembro Desactivado no se añade
    [Fact]
    public async Task Adding_a_deactivated_user_is_a_409()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (gone, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/admin/users/{gone}/deactivate", null)).StatusCode);

        var response = await PutMemberAsync(client, group, gone);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("user_not_active", await CodeAsync(response));
        Assert.Equal(0, await rig.CountAsync("group_members"));
    }

    // Escenario: nadie se añade a un grupo a sí mismo (Q61)
    [Fact]
    public async Task Nobody_adds_themselves_to_a_group_not_even_the_superadmin()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");

        var response = await PutMemberAsync(client, group, root);

        await AssertDeniedAsync(rig, response, "cannot_add_self", root, 1);
        Assert.Equal(0, await rig.CountAsync("group_members"));
    }

    // Escenario: nadie se quita de un grupo a sí mismo (Q68), pero el superadmin quita a marta
    [Fact]
    public async Task Nobody_removes_themselves_but_the_superadmin_removes_another_member()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");
        await PutMemberAsync(client, group, marta);
        await rig.AddMemberDirectAsync(group, root);

        var self = await RemoveMemberAsync(client, group, root);
        var other = await RemoveMemberAsync(client, group, marta);

        await AssertDeniedAsync(rig, self, "cannot_remove_self", root, 1);
        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        Assert.Equal(1, await rig.CountAsync("group_members", $"\"UserId\" = '{root}'"));
        Assert.Equal(0, await rig.CountAsync("group_members", $"\"UserId\" = '{marta}'"));
    }

    // Añadir y quitar son idempotentes: dos llamadas, un solo efecto y una sola auditoría
    [Fact]
    public async Task Adding_and_removing_a_member_twice_is_idempotent_with_one_audit_entry_each()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");

        Assert.Equal(HttpStatusCode.NoContent, (await PutMemberAsync(client, group, marta)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutMemberAsync(client, group, marta)).StatusCode);
        Assert.Equal(1, await rig.CountAsync("group_members"));
        Assert.Single(await rig.AuditAsync("authorization.group.member_added"));
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveMemberAsync(client, group, marta)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveMemberAsync(client, group, marta)).StatusCode);
        Assert.Equal(0, await rig.CountAsync("group_members"));
        Assert.Single(await rig.AuditAsync("authorization.group.member_removed"));
    }

    // Renombrar, listar con filtro y paginación, y el detalle de un grupo desconocido
    [Fact]
    public async Task Renaming_listing_with_a_filter_and_the_unknown_group_follow_the_contract()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var client = rig.Client(rootBearer);
        var familia = await CreateAsync(client, "Familia");
        await CreateAsync(client, "Amigos");
        await CreateAsync(client, "Primos");

        var renamed = await client.PatchAsJsonAsync($"/api/admin/groups/{familia}", new { name = "Familia cercana" });
        var filtered = await BodyAsync(await client.GetAsync("/api/admin/groups?q=FAMIL"));
        var first = await BodyAsync(await client.GetAsync("/api/admin/groups?limit=2"));
        var second = await BodyAsync(await client.GetAsync($"/api/admin/groups?limit=2&cursor={Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!)}"));
        var badCursor = await client.GetAsync("/api/admin/groups?cursor=not-a-guid");
        var missing = await client.GetAsync($"/api/admin/groups/{Guid.NewGuid()}");
        var missingRename = await client.PatchAsJsonAsync($"/api/admin/groups/{Guid.NewGuid()}", new { name = "X" });
        var clash = await client.PatchAsJsonAsync($"/api/admin/groups/{familia}", new { name = "amigos" });

        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        Assert.Equal(["Familia cercana"], filtered.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
        Assert.Equal("invalid_cursor", await CodeAsync(badCursor));
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        Assert.Equal(1, second.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        Assert.Equal((HttpStatusCode.NotFound, "group_not_found"), (missing.StatusCode, await CodeAsync(missing)));
        Assert.Equal((HttpStatusCode.NotFound, "group_not_found"), (missingRename.StatusCode, await CodeAsync(missingRename)));
        Assert.Equal((HttpStatusCode.Conflict, "group_name_taken"), (clash.StatusCode, await CodeAsync(clash)));
        Assert.Single(await rig.AuditAsync("authorization.group.renamed"));
    }

    // Un admin solo ve sus grupos; el superadmin puede nombrar a un admin gestor y no a quien no lo es
    [Fact]
    public async Task An_admin_lists_only_its_own_groups_and_the_superadmin_names_a_manager_who_is_an_admin()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (plain, _) = await rig.UserAsync("user");
        var root = rig.Client(rootBearer);
        await CreateAsync(root, "Del superadmin");
        var managed = await CreateAsync(root, "Del admin", admin);
        var notAnAdmin = await root.PostAsJsonAsync("/api/admin/groups", new { name = "Raro", managedByAdminUserId = plain });
        var unknown = await root.PostAsJsonAsync("/api/admin/groups", new { name = "Fantasma", managedByAdminUserId = Guid.NewGuid() });

        var list = await BodyAsync(await rig.Client(adminBearer).GetAsync("/api/admin/groups"));

        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(managed, item.GetProperty("id").GetGuid());
        Assert.Equal((HttpStatusCode.Conflict, "not_an_admin"), (notAnAdmin.StatusCode, await CodeAsync(notAnAdmin)));
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal(2, await rig.CountAsync("user_groups"));
    }

    // Quitar a alguien de un grupo y añadir a un usuario desconocido
    [Fact]
    public async Task Adding_an_unknown_user_or_to_an_unknown_group_is_a_404()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");

        var noUser = await PutMemberAsync(client, group, Guid.NewGuid());
        var noGroup = await PutMemberAsync(client, Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (noUser.StatusCode, await CodeAsync(noUser)));
        Assert.Equal((HttpStatusCode.NotFound, "group_not_found"), (noGroup.StatusCode, await CodeAsync(noGroup)));
    }

    // Concurrencia (determinista): un añadido que espera la fila del grupo mientras otra transacción borra el grupo no deja miembros huérfanos
    [Fact]
    public async Task An_add_waiting_on_the_group_row_while_the_group_is_deleted_leaves_no_orphan_member()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (marta, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);
        var group = await CreateAsync(client, "Familia");
        await using var side = new NpgsqlConnection(rig.ConnectionString);
        await side.OpenAsync();
        await using var transaction = await side.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand($"SELECT 1 FROM \"authorization\".user_groups WHERE \"Id\" = '{group}' FOR UPDATE", side, transaction))
            await hold.ExecuteScalarAsync();

        var add = PutMemberAsync(client, group, marta);
        while (await rig.ScalarAsync<long>(
                   $"SELECT count(*) FROM pg_stat_activity WHERE datname = '{new NpgsqlConnectionStringBuilder(rig.ConnectionString).Database}' AND wait_event_type = 'Lock'") == 0)
            Assert.False(add.IsCompleted, "the add finished without waiting for the group row");
        await using (var delete = new NpgsqlCommand($"DELETE FROM \"authorization\".user_groups WHERE \"Id\" = '{group}'", side, transaction))
            await delete.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        var response = await add;

        Assert.Equal((HttpStatusCode.NotFound, "group_not_found"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, await rig.CountAsync("group_members"));
    }
}
