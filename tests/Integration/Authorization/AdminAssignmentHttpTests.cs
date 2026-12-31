using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Authorization.Application.Ports;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using StorageUserId = DeviceCloud.Storage.Domain.UserId;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0079: the admin assignments over HTTP, real PostgreSQL and the real Host (ADR-0017, integration layer). Users, Spaces and Tokens are real rows;
/// each test has its own database.
/// </summary>
public sealed class AdminAssignmentHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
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

        public async Task<(Guid Id, string Bearer)> UserAsync(string role)
        {
            var id = Guid.NewGuid();
            return (id, await Host.MintAsync("pwa", id, role: role));
        }

        public async Task<T> ScalarAsync<T>(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }

        public async Task<Guid> SpaceAsync(Guid owner, string name)
        {
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var (space, root) = Space.Create(SpaceId.New(), NodeId.New(), NodeName.Create(name), SpaceKind.Shared, new StorageUserId(owner), null, null, 30, DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().AddAsync(space, root, CancellationToken.None);
            return space.Id.Value;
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
        var database = $"assign_{Guid.NewGuid():N}";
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

    private static string AdminPath(Guid admin, string tail = "") => $"/api/admin/admins/{admin}/assignments{tail}";

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    private static Task<long> RowsAsync(Rig rig, Guid admin) =>
        rig.ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"AdminUserId\" = '{admin}'");

    // Escenario: el superadmin asigna un Espacio y un usuario a un admin
    [Fact]
    public async Task A_superadmin_assigns_a_Space_and_a_user_and_the_assignments_are_listed_and_audited()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        var client = rig.Client(rootBearer);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/users/{lucia}"), null)).StatusCode);

        var list = await client.GetAsync(AdminPath(admin));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = await BodyAsync(list);
        var assignedSpace = Assert.Single(body.GetProperty("spaces").EnumerateArray());
        Assert.Equal(space, assignedSpace.GetProperty("spaceId").GetGuid());
        Assert.Equal("Fotos", assignedSpace.GetProperty("name").GetString());
        Assert.Equal("manual", assignedSpace.GetProperty("origin").GetString());
        Assert.NotEqual(JsonValueKind.Null, assignedSpace.GetProperty("assignedAt").ValueKind);
        var assignedUser = Assert.Single(body.GetProperty("users").EnumerateArray());
        Assert.Equal(lucia, assignedUser.GetProperty("userId").GetGuid());
        Assert.Equal("manual", assignedUser.GetProperty("origin").GetString());

        var created = await rig.AuditAsync("authorization.admin_assignment.created");
        Assert.Equal(2, created.Count);
        Assert.All(created, e =>
        {
            Assert.Equal(root, e.PrincipalId);
            Assert.Equal("Succeeded", Details(e).GetProperty("outcome").GetString());
            Assert.Equal(admin, Details(e).GetProperty("targetId").GetGuid());
            Assert.Equal("manual", Details(e).GetProperty("data").GetProperty("origin").GetString());
        });
    }

    // Escenario: asignar dos veces es idempotente
    [Fact]
    public async Task Assigning_twice_is_idempotent_with_one_row_and_one_audit_entry()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        var client = rig.Client(rootBearer);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);

        Assert.Equal(1, await RowsAsync(rig, admin));
        Assert.Single(await rig.AuditAsync("authorization.admin_assignment.created"));
    }

    // Escenario: un admin no se asigna nada a sí mismo
    [Fact]
    public async Task An_admin_cannot_assign_to_themselves_403_superadmin_required_and_the_denial_is_audited()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");

        var response = await rig.Client(adminBearer).PutAsync(AdminPath(admin, $"/users/{lucia}"), null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("superadmin_required", await CodeAsync(response));
        Assert.Equal(0, await RowsAsync(rig, admin));
        var denied = Assert.Single(await rig.AuditAsync("authorization.access.denied"));
        Assert.Equal(admin, denied.PrincipalId);
        Assert.Equal("Denied", Details(denied).GetProperty("outcome").GetString());
        Assert.Empty(await rig.AuditAsync("authorization.admin_assignment.created"));
    }

    // Escenario: el destino no es un admin / el objetivo no es asignable
    [Fact]
    public async Task Assigning_to_a_non_admin_is_409_not_an_admin_and_assigning_an_admin_is_409_target_not_assignable()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (otherAdmin, _) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");
        var client = rig.Client(rootBearer);

        var notAdmin = await client.PutAsync(AdminPath(lucia, $"/users/{lucia}"), null);
        var notAssignable = await client.PutAsync(AdminPath(admin, $"/users/{otherAdmin}"), null);

        Assert.Equal(HttpStatusCode.Conflict, notAdmin.StatusCode);
        Assert.Equal("not_an_admin", await CodeAsync(notAdmin));
        Assert.Equal(HttpStatusCode.Conflict, notAssignable.StatusCode);
        Assert.Equal("target_not_assignable", await CodeAsync(notAssignable));
        Assert.Equal(0, await rig.ScalarAsync<long>("SELECT count(*) FROM \"authorization\".admin_assignments"));
    }

    // Escenario: Espacio inexistente o en borrado; usuario inexistente
    [Fact]
    public async Task Unknown_user_Space_and_a_Deleting_Space_are_404_user_not_found_404_space_not_found_and_409_space_deleting()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var deleting = await rig.SpaceAsync(Guid.NewGuid(), "Viejo");
        await rig.ScalarAsync<long>($"WITH u AS (UPDATE storage.spaces SET \"State\" = 'Deleting' WHERE \"Id\" = '{deleting}' RETURNING 1) SELECT count(*) FROM u");
        var client = rig.Client(rootBearer);

        var noUser = await client.PutAsync(AdminPath(Guid.NewGuid(), $"/spaces/{deleting}"), null);
        var noSpace = await client.PutAsync(AdminPath(admin, $"/spaces/{Guid.NewGuid()}"), null);
        var gone = await client.PutAsync(AdminPath(admin, $"/spaces/{deleting}"), null);
        var noTarget = await client.PutAsync(AdminPath(admin, $"/users/{Guid.NewGuid()}"), null);

        Assert.Equal(HttpStatusCode.NotFound, noUser.StatusCode);
        Assert.Equal("user_not_found", await CodeAsync(noUser));
        Assert.Equal(HttpStatusCode.NotFound, noSpace.StatusCode);
        Assert.Equal("space_not_found", await CodeAsync(noSpace));
        Assert.Equal(HttpStatusCode.Conflict, gone.StatusCode);
        Assert.Equal("space_deleting", await CodeAsync(gone));
        Assert.Equal(HttpStatusCode.NotFound, noTarget.StatusCode);
        Assert.Equal("user_not_found", await CodeAsync(noTarget));
    }

    // Escenario: GET /api/me/assignments solo para admin
    [Fact]
    public async Task My_assignments_are_listed_for_an_admin_and_a_user_gets_403_insufficient_role()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (user, userBearer) = await rig.UserAsync("user");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);

        var mine = await rig.Client(adminBearer).GetAsync("/api/me/assignments");
        var denied = await rig.Client(userBearer).GetAsync("/api/me/assignments");

        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(space, Assert.Single((await BodyAsync(mine)).GetProperty("spaces").EnumerateArray()).GetProperty("spaceId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(denied));
        var entry = Assert.Single(await rig.AuditAsync("authorization.access.denied"));
        Assert.Equal(user, entry.PrincipalId);
        Assert.Equal("Denied", Details(entry).GetProperty("outcome").GetString());
    }

    // Escenarios: Espacio dinámico del propietario asignado (Q53) y su desaparición
    [Fact]
    public async Task A_Space_of_an_assigned_user_is_listed_as_owner_assigned_and_disappears_with_the_assignment()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var viajes = await rig.SpaceAsync(pablo, "Viajes");
        var client = rig.Client(rootBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/users/{pablo}"), null)).StatusCode);

        var space = Assert.Single((await BodyAsync(await client.GetAsync(AdminPath(admin)))).GetProperty("spaces").EnumerateArray());

        Assert.Equal(viajes, space.GetProperty("spaceId").GetGuid());
        Assert.Equal("owner_assigned", space.GetProperty("origin").GetString());
        Assert.Equal(pablo, space.GetProperty("viaUserId").GetGuid());
        Assert.True(!space.TryGetProperty("assignedAt", out var at) || at.ValueKind == JsonValueKind.Null);
        Assert.Equal(0, await rig.ScalarAsync<long>($"SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"TargetType\" = 'Space'"));
        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var scopeService = scope.ServiceProvider.GetRequiredService<IAdministrationScope>();
            Assert.True(await scopeService.CanAdministerSpaceAsync(Pwa(admin, DeviceCloud.Identity.Contracts.GlobalRole.Admin), viajes, default));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(AdminPath(admin, $"/users/{pablo}"))).StatusCode);

        Assert.Empty((await BodyAsync(await client.GetAsync(AdminPath(admin)))).GetProperty("spaces").EnumerateArray());
        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var scopeService = scope.ServiceProvider.GetRequiredService<IAdministrationScope>();
            Assert.False(await scopeService.CanAdministerSpaceAsync(Pwa(admin, DeviceCloud.Identity.Contracts.GlobalRole.Admin), viajes, default));
        }
    }

    // Escenarios: quitar un Espacio alcanzable por su propietario, con y sin fila explícita
    [Fact]
    public async Task Removing_a_Space_reachable_via_its_owner_is_409_space_reachable_via_user_and_an_explicit_row_is_kept()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var viajes = await rig.SpaceAsync(pablo, "Viajes");
        var client = rig.Client(rootBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/users/{pablo}"), null)).StatusCode);

        var without = await client.DeleteAsync(AdminPath(admin, $"/spaces/{viajes}"));

        Assert.Equal(HttpStatusCode.Conflict, without.StatusCode);
        Assert.Equal("space_reachable_via_user", await CodeAsync(without));
        Assert.Equal(pablo, (await BodyAsync(without)).GetProperty("viaUserId").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/spaces/{viajes}"), null)).StatusCode);
        var with = await client.DeleteAsync(AdminPath(admin, $"/spaces/{viajes}"));

        Assert.Equal(HttpStatusCode.Conflict, with.StatusCode);
        Assert.Equal("space_reachable_via_user", await CodeAsync(with));
        Assert.Equal(1, await rig.ScalarAsync<long>("SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"TargetType\" = 'Space'"));
        Assert.Empty(await rig.AuditAsync("authorization.admin_assignment.removed"));
    }

    // Escenarios: quitar una asignación explícita; quitar la que no existe
    [Fact]
    public async Task Removing_an_explicit_assignment_is_204_and_audited_and_removing_a_missing_one_is_404_assignment_not_found()
    {
        await using var rig = await StartAsync();
        var (root, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        var client = rig.Client(rootBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);

        var removed = await client.DeleteAsync(AdminPath(admin, $"/spaces/{space}"));
        var missingSpace = await client.DeleteAsync(AdminPath(admin, $"/spaces/{space}"));
        var missingUser = await client.DeleteAsync(AdminPath(admin, $"/users/{lucia}"));

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(0, await RowsAsync(rig, admin));
        var entry = Assert.Single(await rig.AuditAsync("authorization.admin_assignment.removed"));
        Assert.Equal(root, entry.PrincipalId);
        Assert.Equal("Succeeded", Details(entry).GetProperty("outcome").GetString());
        Assert.Equal("manual", Details(entry).GetProperty("data").GetProperty("origin").GetString());
        Assert.Equal(HttpStatusCode.NotFound, missingSpace.StatusCode);
        Assert.Equal("assignment_not_found", await CodeAsync(missingSpace));
        Assert.Equal(HttpStatusCode.NotFound, missingUser.StatusCode);
        Assert.Equal("assignment_not_found", await CodeAsync(missingUser));
    }

    // GET /api/admin/assignments
    [Fact]
    public async Task The_admins_of_a_Space_or_a_user_are_listed_and_the_filter_needs_exactly_one_of_them()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var viajes = await rig.SpaceAsync(pablo, "Viajes");
        var client = rig.Client(rootBearer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(AdminPath(admin, $"/users/{pablo}"), null)).StatusCode);

        var byUser = await client.GetAsync($"/api/admin/assignments?userId={pablo}");
        var bySpace = await client.GetAsync($"/api/admin/assignments?spaceId={viajes}");
        var neither = await client.GetAsync("/api/admin/assignments");
        var both = await client.GetAsync($"/api/admin/assignments?userId={pablo}&spaceId={viajes}");
        var noSpace = await client.GetAsync($"/api/admin/assignments?spaceId={Guid.NewGuid()}");

        var row = Assert.Single((await BodyAsync(byUser)).EnumerateArray());
        Assert.Equal(admin, row.GetProperty("adminUserId").GetGuid());
        Assert.Equal("manual", row.GetProperty("origin").GetString());
        Assert.Equal(HttpStatusCode.OK, bySpace.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, neither.StatusCode);
        Assert.Equal("invalid_query", await CodeAsync(neither));
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal("invalid_query", await CodeAsync(both));
        Assert.Equal(HttpStatusCode.OK, noSpace.StatusCode);
        Assert.Empty((await BodyAsync(noSpace)).EnumerateArray());
    }

    // Escenario: un Token no gestiona asignaciones
    [Fact]
    public async Task A_Token_is_denied_with_403_interactive_session_required_on_every_endpoint()
    {
        await using var rig = await StartAsync();
        var (root, _) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        string secret;
        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(DeviceCloud.Identity.Domain.TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                DeviceCloud.Identity.Domain.Token.Issue(DeviceCloud.Identity.Domain.TokenId.New(), new DeviceCloud.Identity.Domain.UserId(root),
                    DeviceCloud.Identity.Domain.TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash,
                    DeviceCloud.Identity.Domain.TokenScope.Create([Guid.NewGuid()], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            secret = generated.Secret;
        }
        var client = rig.Client(secret);

        var responses = new[]
        {
            await client.GetAsync(AdminPath(admin)),
            await client.PutAsync(AdminPath(admin, $"/users/{Guid.NewGuid()}"), null),
            await client.DeleteAsync(AdminPath(admin, $"/spaces/{Guid.NewGuid()}")),
            await client.GetAsync($"/api/admin/assignments?userId={admin}"),
            await client.GetAsync("/api/me/assignments"),
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        foreach (var response in responses)
            Assert.Equal("interactive_session_required", await CodeAsync(response));
        Assert.Empty(await rig.AuditAsync("authorization.admin_assignment.created"));
    }

    // Una asignación a un usuario cuyo rol cambió en la base queda inerte (authorization.md 7.9)
    [Fact]
    public async Task An_assignment_is_inert_after_the_admin_loses_the_role_in_the_database()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var space = await rig.SpaceAsync(Guid.NewGuid(), "Fotos");
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AdminPath(admin, $"/spaces/{space}"), null)).StatusCode);
        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var scopeService = scope.ServiceProvider.GetRequiredService<IAdministrationScope>();
            Assert.True(await scopeService.CanAdministerSpaceAsync(Pwa(admin, DeviceCloud.Identity.Contracts.GlobalRole.Admin), space, default));
        }

        Assert.Equal(1, await rig.ScalarAsync<long>($"WITH u AS (UPDATE identity.users SET \"Role\" = 'User' WHERE \"Id\" = '{admin}' RETURNING 1) SELECT count(*) FROM u"));

        await using (var scope = rig.Host.Factory.Services.CreateAsyncScope())
        {
            var scopeService = scope.ServiceProvider.GetRequiredService<IAdministrationScope>();
            // The row stays, but the scope of the user is empty: the role is read from Identity on each call.
            Assert.Equal(AdministrationScopeSnapshot.Empty, await scopeService.GetScopeAsync(admin, default));
        }
        Assert.Equal(1, await RowsAsync(rig, admin));
    }

    // El propietario actual se lee de Storage en cada llamada (Q53)
    [Fact]
    public async Task The_dynamic_scope_follows_the_current_owner_of_the_Space_in_the_database()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, _) = await rig.UserAsync("admin");
        var (pablo, _) = await rig.UserAsync("user");
        var (lucia, _) = await rig.UserAsync("user");
        var viajes = await rig.SpaceAsync(lucia, "Viajes");
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AdminPath(admin, $"/users/{pablo}"), null)).StatusCode);

        async Task<bool> CanAsync()
        {
            await using var scope = rig.Host.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IAdministrationScope>().CanAdministerSpaceAsync(Pwa(admin, DeviceCloud.Identity.Contracts.GlobalRole.Admin), viajes, default);
        }

        Assert.False(await CanAsync());
        Assert.Equal(1, await rig.ScalarAsync<long>($"WITH u AS (UPDATE storage.spaces SET \"OwnerUserId\" = '{pablo}' WHERE \"Id\" = '{viajes}' RETURNING 1) SELECT count(*) FROM u"));
        Assert.True(await CanAsync());
    }

    private static DeviceCloud.Identity.Contracts.CurrentPrincipal Pwa(Guid user, DeviceCloud.Identity.Contracts.GlobalRole role) =>
        new(DeviceCloud.Identity.Contracts.PrincipalType.User, user, user, role, null, Guid.NewGuid(), DeviceCloud.Identity.Contracts.SessionKind.Pwa);
}
