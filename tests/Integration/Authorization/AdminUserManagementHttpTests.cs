using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DeviceCloud.Integration.Tests.Authorization;

/// <summary>
/// Issue 0080: an admin manages only the users assigned to it, over HTTP with real PostgreSQL and the real Host (ADR-0017, integration layer).
/// Each test has its own database; users and assignments are real rows.
/// </summary>
public sealed class AdminUserManagementHttpTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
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
        var database = $"usermgmt_{Guid.NewGuid():N}";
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

    private static string AssignUser(Guid admin, Guid user) => $"/api/admin/admins/{admin}/assignments/users/{user}";

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await BodyAsync(response)).GetProperty("code").GetString();

    private static JsonElement Details(AuditEntry entry) => JsonDocument.Parse(entry.DetailsJson).RootElement;

    private static async Task AssignAsync(Rig rig, string rootBearer, Guid admin, Guid user) =>
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Client(rootBearer).PutAsync(AssignUser(admin, user), null)).StatusCode);

    private static async Task AssertDeniedAsync(Rig rig, HttpResponseMessage response, Guid admin, int expectedDenials)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(response));
        var denied = await rig.AuditAsync("identity.access.denied");
        Assert.Equal(expectedDenials, denied.Count);
        Assert.All(denied, e =>
        {
            Assert.Equal(admin, e.PrincipalId);
            Assert.Equal("Denied", Details(e).GetProperty("outcome").GetString());
        });
    }

    // Escenario: un admin lista solo a los usuarios que tiene asignados / el superadmin lista a todos
    [Fact]
    public async Task An_admin_lists_only_assigned_users_and_the_superadmin_lists_all()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (ana, _) = await rig.UserAsync("user");
        var (lucia, _) = await rig.UserAsync("user");
        await AssignAsync(rig, rootBearer, admin, lucia);

        var mine = await rig.Client(adminBearer).GetAsync("/api/admin/users");
        var all = await rig.Client(rootBearer).GetAsync("/api/admin/users");

        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var ids = (await BodyAsync(mine)).EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).ToArray();
        Assert.Equal([lucia], ids);
        Assert.DoesNotContain(ana, ids);
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var allIds = (await BodyAsync(all)).EnumerateArray().Select(u => u.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(ana, allIds);
        Assert.Contains(lucia, allIds);
        Assert.Contains(admin, allIds);
    }

    // Escenario: el admin no puede resetear la contraseña de un usuario no asignado
    [Fact]
    public async Task An_admin_resetting_the_password_of_a_non_assigned_user_is_403_user_not_manageable_and_audited()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (ana, _) = await rig.UserAsync("user");

        var response = await rig.Client(adminBearer).PostAsync($"/api/admin/users/{ana}/password-reset", null);

        await AssertDeniedAsync(rig, response, admin, 1);
        Assert.Empty(await rig.AuditAsync("identity.password.reset_issued"));
    }

    // Escenario: el admin desactiva a un usuario asignado
    [Fact]
    public async Task An_admin_deactivates_an_assigned_user_with_204_and_not_a_non_assigned_one()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");
        var (ana, _) = await rig.UserAsync("user");
        await AssignAsync(rig, rootBearer, admin, lucia);

        var assigned = await rig.Client(adminBearer).PostAsync($"/api/admin/users/{lucia}/deactivate", null);
        var other = await rig.Client(adminBearer).PostAsync($"/api/admin/users/{ana}/deactivate", null);

        Assert.Equal(HttpStatusCode.NoContent, assigned.StatusCode);
        var deactivated = Assert.Single(await rig.AuditAsync("identity.user.deactivated"));
        Assert.Equal(admin, deactivated.PrincipalId);
        await AssertDeniedAsync(rig, other, admin, 1);
    }

    // Escenario: el admin crea a «nuria» y le reenvía la invitación (asignación automática, Q52)
    [Fact]
    public async Task An_admin_creates_a_user_which_is_assigned_automatically_and_can_reissue_the_invitation()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var client = rig.Client(adminBearer);

        var create = await client.PostAsJsonAsync("/api/admin/users", new { userName = "nuria", displayName = "Nuria", role = "user" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var nuria = Guid.Parse(create.Headers.Location!.ToString().Split('/')[^1]);

        var reissue = await client.PostAsync($"/api/admin/users/{nuria}/invitation", null);

        Assert.Equal(HttpStatusCode.Created, reissue.StatusCode);
        Assert.Equal(1, await rig.ScalarAsync<long>(
            $"SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"AdminUserId\" = '{admin}' AND \"TargetId\" = '{nuria}'"));
        var assignment = Assert.Single(await rig.AuditAsync("authorization.admin_assignment.created"));
        Assert.Equal(admin, assignment.PrincipalId);
        Assert.Equal("Succeeded", Details(assignment).GetProperty("outcome").GetString());
        Assert.Equal("created_by_admin", Details(assignment).GetProperty("data").GetProperty("origin").GetString());
        Assert.Equal(nuria, Guid.Parse(Details(assignment).GetProperty("data").GetProperty("targetId").GetString()!));
    }

    // Escenario: los Dispositivos y los Tokens de un usuario no asignado no son visibles ni revocables
    [Fact]
    public async Task An_admin_listing_Devices_or_revoking_a_Token_of_a_non_assigned_user_is_403_user_not_manageable()
    {
        await using var rig = await StartAsync();
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (ana, anaBearer) = await rig.UserAsync("user");
        var anaNode = Guid.NewGuid(); // issue 0088: a Token needs an existing Node on which the issuer holds token.issue
        await IdentityHttp.SeedOwnedNodeAsync(rig.Host, new DeviceCloud.Identity.Domain.UserId(ana), "ana", anaNode);
        var issued = await rig.Client(anaBearer).PostAsJsonAsync("/api/tokens", new
        {
            name = "asistente", kind = "api_key", scopeNodeIds = new[] { anaNode }, scopeActions = new[] { "read" },
            expiresAt = DateTimeOffset.UtcNow.AddDays(30),
        });
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var tokenId = (await BodyAsync(issued)).GetProperty("id").GetGuid();

        var devices = await rig.Client(adminBearer).GetAsync($"/api/devices?userId={ana}");
        var revoke = await rig.Client(adminBearer).PostAsync($"/api/tokens/{tokenId}/revoke", null);

        Assert.Equal(HttpStatusCode.Forbidden, devices.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(devices));
        await AssertDeniedAsync(rig, revoke, admin, 2);
        Assert.Empty(await rig.AuditAsync("identity.token.revoked"));
    }

    // Escenario: la asignación queda inerte si el usuario pasa a ser admin
    [Fact]
    public async Task The_assignment_is_inert_after_the_user_is_promoted_to_admin()
    {
        await using var rig = await StartAsync();
        var (_, rootBearer) = await rig.UserAsync("superadmin");
        var (admin, adminBearer) = await rig.UserAsync("admin");
        var (lucia, _) = await rig.UserAsync("user");
        await AssignAsync(rig, rootBearer, admin, lucia);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client(adminBearer).GetAsync($"/api/admin/users/{lucia}")).StatusCode);

        Assert.Equal(1, await rig.ScalarAsync<long>($"WITH u AS (UPDATE identity.users SET \"Role\" = 'Admin' WHERE \"Id\" = '{lucia}' RETURNING 1) SELECT count(*) FROM u"));
        var response = await rig.Client(adminBearer).PostAsync($"/api/admin/users/{lucia}/password-reset", null);

        await AssertDeniedAsync(rig, response, admin, 1);
        Assert.Equal(1, await rig.ScalarAsync<long>(
            $"SELECT count(*) FROM \"authorization\".admin_assignments WHERE \"AdminUserId\" = '{admin}' AND \"TargetId\" = '{lucia}'"));
    }
}
