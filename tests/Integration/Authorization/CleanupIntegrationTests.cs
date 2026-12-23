using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Application.Assignments;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0091: the clean-up of ACLs and admin assignments when Nodes, Spaces and roles disappear, with the real Host, the real events of Storage and
/// Identity, and PostgreSQL. Each test has its own database.
/// </summary>
public sealed partial class CleanupIntegrationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World(OidcTestHost host, string connectionString) : IAsyncDisposable
    {
        public OidcTestHost Host { get; } = host;
        public string Root { get; set; } = "";
        public string Lucia { get; set; } = "";
        public Guid MartaId { get; set; }
        public Guid LuciaId { get; set; }
        public Guid PabloId { get; set; }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        public Task<long> AclRowsAsync(params Guid[] nodes) =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".node_acls WHERE \"NodeId\" = ANY(ARRAY[{Ids(nodes)}]::uuid[])");

        public Task<long> AceRowsAsync(params Guid[] nodes) =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".aces WHERE \"NodeId\" = ANY(ARRAY[{Ids(nodes)}]::uuid[])");

        public Task<long> AssignmentRowsAsync(Guid admin) =>
            ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"AdminUserId\" = '{admin}'");

        private static string Ids(Guid[] nodes) => string.Join(",", nodes.Select(n => $"'{n}'"));

        public async Task<List<AuditEntry>> AuditAsync(string action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().Where(e => e.Action == action).ToListAsync();
        }

        public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider);
        }

        public ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
            return Host.DisposeAsync();
        }
    }

    private async Task<World> StartAsync(Action<IServiceCollection>? configureServices = null)
    {
        var database = $"cleanup_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, configureServices: configureServices);
        var world = new World(host, connectionString);
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        world.MartaId = (await SeedUserAsync(host, "marta", IdentityRole.Admin)).Value;
        world.LuciaId = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        world.PabloId = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
        world.Root = await LoginAsync(host, "root");
        world.Lucia = await LoginAsync(host, "lucia");
        return world;
    }

    private static JsonElement Data(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement.GetProperty("data");

    private static async Task<(Guid Space, Guid Root)> CreateSpaceAsync(World w, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = w.LuciaId }, w.Root);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    private static async Task<Guid> FolderAsync(World w, Guid parent, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{parent}/folders", new { name }, w.Lucia);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private static async Task GrantReadAsync(World w, Guid node)
    {
        var put = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/entries/user/{w.PabloId}", new { allow = new[] { "read" } }, w.Lucia);
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
    }

    private static async Task CutInheritanceAsync(World w, Guid node)
    {
        var put = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{node}/acl/inheritance", new { inherit = false }, w.Lucia);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
    }

    private static async Task AssignAsync(World w, string tail)
    {
        var put = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/admins/{w.MartaId}/assignments/{tail}", null, w.Root);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
    }

    private static async Task<(Guid Viejo, Guid Sub)> TrashedTreeAsync(World w)
    {
        var (space, root) = await CreateSpaceAsync(w, "Lucía");
        var viejo = await FolderAsync(w, root, "Viejo");
        var sub = await FolderAsync(w, viejo, "Sub");
        await GrantReadAsync(w, viejo);
        await CutInheritanceAsync(w, viejo);
        await GrantReadAsync(w, sub);
        Assert.Equal(2, await w.AclRowsAsync(viejo, sub));
        Assert.Equal(2, await w.AceRowsAsync(viejo, sub));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{viejo}", null, w.Lucia)).StatusCode);
        var emptied = await SendAsync(w.Host, HttpMethod.Post, $"/api/spaces/{space}/trash/empty", new { confirm = true }, w.Lucia);
        Assert.Equal(HttpStatusCode.OK, emptied.StatusCode);
        return (viejo, sub);
    }

    // Escenario: purgar un Nodo (vaciar la papelera) borra su ACL y las de sus descendientes
    [Fact]
    public async Task Purging_a_Node_removes_its_ACL_and_the_ACL_of_its_descendants()
    {
        await using var w = await StartAsync();

        var (viejo, sub) = await TrashedTreeAsync(w);

        Assert.Equal(0, await w.AclRowsAsync(viejo, sub));
        Assert.Equal(0, await w.AceRowsAsync(viejo, sub));
    }

    // Escenario: eliminar un Espacio borra sus ACE y sus asignaciones
    [Fact]
    public async Task Deleting_a_Space_removes_its_ACLs_and_its_assignments_and_audits_the_origin()
    {
        await using var w = await StartAsync();
        var (space, root) = await CreateSpaceAsync(w, "Viajes");
        var folder = await FolderAsync(w, root, "Roma");
        await GrantReadAsync(w, folder);
        await AssignAsync(w, $"spaces/{space}");
        Assert.Equal(1, await w.AclRowsAsync(folder));

        var deleted = await SendAsync(w.Host, HttpMethod.Delete, $"/api/spaces/{space}", new { confirmName = "Viajes" }, w.Root);
        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        var purge = await w.InScopeAsync(sp => sp.GetRequiredService<SpaceDeletion>().ProcessAsync(default));
        Assert.Equal(1, purge.SpacesCompleted);

        Assert.Equal(0, await w.ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".node_acls WHERE \"SpaceId\" = '{space}'"));
        Assert.Equal(0, await w.AceRowsAsync(folder));
        Assert.Equal(0, await w.AssignmentRowsAsync(w.MartaId));
        var removed = Assert.Single(await w.AuditAsync("authorization.admin_assignment.removed"), e => Data(e).GetProperty("origin").GetString() == "space_deleted");
        Assert.Equal("space", Data(removed).GetProperty("targetType").GetString());
        Assert.Equal(space.ToString(), Data(removed).GetProperty("targetId").GetString());
    }

    // Escenario: un admin degradado pierde sus asignaciones
    [Fact]
    public async Task A_demoted_admin_loses_her_assignments_and_the_removal_is_audited()
    {
        await using var w = await StartAsync();
        var (space, _) = await CreateSpaceAsync(w, "Lucía");
        await AssignAsync(w, $"spaces/{space}");
        await AssignAsync(w, $"users/{w.LuciaId}");
        Assert.Equal(2, await w.AssignmentRowsAsync(w.MartaId));

        var changed = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/users/{w.MartaId}/role", new { role = "user" }, w.Root);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        Assert.Equal(0, await w.AssignmentRowsAsync(w.MartaId));
        var removed = (await w.AuditAsync("authorization.admin_assignment.removed")).Where(e => Data(e).GetProperty("origin").GetString() == "role_changed").ToList();
        Assert.Equal(2, removed.Count);
    }

    // Escenario: la reconciliación borra una asignación inerte (evento perdido) y marta sigue sin acceso al Nodo
    [Fact]
    public async Task Reconciling_removes_an_inert_assignment_whose_event_was_lost()
    {
        await using var w = await StartAsync();
        var (space, root) = await CreateSpaceAsync(w, "Lucía");
        var fotos = await FolderAsync(w, root, "Fotos");
        await AssignAsync(w, $"spaces/{space}");
        await w.ExecuteAsync($"UPDATE identity.users SET \"Role\" = 'User' WHERE \"Id\" = '{w.MartaId}'");
        Assert.Equal(1, await w.AssignmentRowsAsync(w.MartaId));

        var result = await w.InScopeAsync(sp => sp.GetRequiredService<ReconcileAcl>().RunAsync(default));
        Assert.Equal(1, result.AssignmentsRemoved);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/users/{w.MartaId}/role", new { role = "admin" }, w.Root)).StatusCode);

        Assert.Equal(0, await w.AssignmentRowsAsync(w.MartaId));
        var removed = Assert.Single(await w.AuditAsync("authorization.admin_assignment.removed"));
        Assert.Equal("reconciled", Data(removed).GetProperty("origin").GetString());
        var hidden = await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{fotos}", null, await LoginAsync(w.Host, "marta"));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("node_not_found", (await JsonAsync(hidden)).GetProperty("code").GetString());
    }

    // Escenario: la reconciliación borra una ACL huérfana (evento perdido) y lo audita
    [Fact]
    public async Task Reconciling_removes_an_orphan_ACL_and_audits_it()
    {
        await using var w = await StartAsync();
        var (_, root) = await CreateSpaceAsync(w, "Lucía");
        var kept = await FolderAsync(w, root, "Fotos");
        await GrantReadAsync(w, kept);
        var orphan = Guid.NewGuid();
        await w.ExecuteAsync($"""
            INSERT INTO "authorization".node_acls ("NodeId", "SpaceId", "InheritanceCut", "Version", "UpdatedAt", "UpdatedByUserId")
            VALUES ('{orphan}', '{Guid.NewGuid()}', true, 1, now(), NULL)
            """);

        var result = await w.InScopeAsync(sp => sp.GetRequiredService<ReconcileAcl>().RunAsync(default));

        Assert.Equal(1, result.AclsDeleted);
        Assert.Equal(0, await w.AclRowsAsync(orphan));
        Assert.Equal(1, await w.AclRowsAsync(kept));
        var audit = Assert.Single(await w.AuditAsync("authorization.acl.reconciled"));
        Assert.Equal("1", Data(audit).GetProperty("count").GetString());
        var second = await w.InScopeAsync(sp => sp.GetRequiredService<ReconcileAcl>().RunAsync(default));
        Assert.Equal(new ReconcileAclResult(0, 0), second);
        Assert.Single(await w.AuditAsync("authorization.acl.reconciled"));
    }

    // Escenario: un NodePurged repetido no falla ni cambia nada
    [Fact]
    public async Task A_repeated_NodePurged_neither_fails_nor_changes_anything()
    {
        await using var w = await StartAsync();
        var (viejo, sub) = await TrashedTreeAsync(w);
        var (space, root) = await CreateSpaceAsync(w, "Otro");
        var kept = await FolderAsync(w, root, "Fotos");
        await GrantReadAsync(w, kept);

        await w.InScopeAsync(async sp =>
        {
            var handler = sp.GetRequiredService<IStorageEventHandler<NodePurged>>();
            await handler.HandleAsync(new NodePurged(space, [viejo, sub]), default);
            await handler.HandleAsync(new NodePurged(space, [viejo, sub]), default);
            return 0;
        });

        Assert.Equal(0, await w.AclRowsAsync(viejo, sub));
        Assert.Equal(1, await w.AclRowsAsync(kept));
        Assert.Equal(1, await w.AceRowsAsync(kept));
    }
}
