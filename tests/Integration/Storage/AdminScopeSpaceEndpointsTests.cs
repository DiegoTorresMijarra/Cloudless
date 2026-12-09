using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>
/// Issue 0081: the global administration of Spaces and quotas is restricted to what the admin has assigned
/// (<c>IAdministrationScope</c>), with the real Host, PostgreSQL and the Authorization module (ADR-0017, integration layer).
/// </summary>
public sealed class AdminScopeSpaceEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<(OidcTestHost Host, string ConnectionString)> StartAsync()
    {
        var database = $"adminscope_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var connectionString = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(connectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        return (host, connectionString);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private sealed record AuditRow(string Action, string Outcome, JsonElement Details);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync())
            .Select(e =>
            {
                var json = JsonDocument.Parse(e.DetailsJson).RootElement.Clone();
                return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!, json);
            }).ToList();
    }

    private static Task<HttpResponseMessage> CreateSpace(OidcTestHost host, string bearer, string name, Guid owner) =>
        SendAsync(host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, bearer);

    private static async Task<Guid> CreateAs(OidcTestHost host, string bearer, string name, Guid owner)
    {
        var response = await CreateSpace(host, bearer, name, owner);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> Quota(OidcTestHost host, string bearer, Guid space) =>
        SendAsync(host, HttpMethod.Put, $"/api/spaces/{space}/quota", new { quotaBytes = 500L }, bearer);

    private static Task<HttpResponseMessage> Delete(OidcTestHost host, string bearer, Guid space, string name) =>
        SendAsync(host, HttpMethod.Delete, $"/api/spaces/{space}", new { confirmName = name }, bearer);

    private static Task<HttpResponseMessage> Reassign(OidcTestHost host, string bearer, Guid from, Guid to) =>
        SendAsync(host, HttpMethod.Post, $"/api/admin/users/{from}/spaces/reassign", new { toUserId = to }, bearer);

    private static async Task SetOwnerAsync(string connectionString, Guid space, Guid owner)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("UPDATE storage.spaces SET \"OwnerUserId\" = @o WHERE \"Id\" = @id", connection);
        command.Parameters.AddWithValue("o", owner);
        command.Parameters.AddWithValue("id", space);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static async Task<SpaceState> StateOf(OidcTestHost host, Guid space)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().GetAsync(new SpaceId(space), default))!.State;
    }

    private static async Task<bool> AssignedToSpaceAsync(OidcTestHost host, Guid admin, Guid space)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<DeviceCloud.Authorization.Application.Ports.IAdminAssignmentRepository>();
        var probe = DeviceCloud.Authorization.Domain.AdminAssignment.Create(admin, DeviceCloud.Authorization.Domain.AccessRole.Admin,
            DeviceCloud.Authorization.Domain.AdminTargetType.Space, space, null, DeviceCloud.Authorization.Domain.AdminAssignmentOrigin.CreatedByAdmin);
        // AddAsync answers false when the assignment already exists (idempotent), which is what proves it is there.
        return !await repository.AddAsync(probe, CancellationToken.None);
    }

    private sealed record World(OidcTestHost Host, string ConnectionString, string Root, string Ana, Guid AnaId, Guid Lucia, Guid Pablo, Guid Otto);

    private async Task<World> WorldAsync()
    {
        var (host, cs) = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var otto = await SeedUserAsync(host, "otto", IdentityRole.Admin);
        await AssignAsync(host, ana, lucia);
        return new World(host, cs, await LoginAsync(host, "root"), await LoginAsync(host, "ana"), ana.Value, lucia.Value, pablo.Value, otto.Value);
    }

    // Escenario: un admin crea un Espacio para un user asignado y lo administra
    [Fact]
    public async Task An_admin_creates_a_Space_for_an_assigned_user_and_administers_it()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;

        var space = await CreateAs(w.Host, w.Ana, "Familia", w.Lucia);

        Assert.Equal(HttpStatusCode.NoContent, (await Quota(w.Host, w.Ana, space)).StatusCode);
    }

    // Escenario: crear para un user no asignado
    [Fact]
    public async Task An_admin_cannot_create_for_an_unassigned_user_and_the_denial_is_audited()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;

        var response = await CreateSpace(w.Host, w.Ana, "Otros", w.Pablo);

        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (response.StatusCode, await CodeAsync(response)));
        var denied = Assert.Single(await AuditAsync(w.Host, "storage.access.denied"));
        Assert.Equal("Denied", denied.Outcome);
    }

    // Escenario: cuota de un Espacio no asignado / de un user asignado / tras el cambio de propietario
    [Fact]
    public async Task The_quota_of_a_Space_needs_the_assignment_and_is_lost_when_the_owner_changes()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var ofPablo = await CreateAs(w.Host, w.Root, "DePablo", w.Pablo);
        var ofLucia = await CreateAs(w.Host, w.Root, "DeLucia", w.Lucia);

        var unassigned = await Quota(w.Host, w.Ana, ofPablo);
        var assigned = await Quota(w.Host, w.Ana, ofLucia);
        await SetOwnerAsync(w.ConnectionString, ofLucia, w.Pablo); // the superadmin changed the owner
        var afterChange = await Quota(w.Host, w.Ana, ofLucia);

        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (unassigned.StatusCode, await CodeAsync(unassigned)));
        Assert.Equal(HttpStatusCode.NoContent, assigned.StatusCode);
        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (afterChange.StatusCode, await CodeAsync(afterChange)));
    }

    // Escenario: borrar un Espacio asignado
    [Fact]
    public async Task An_admin_deletes_a_Space_of_an_assigned_user_but_not_of_an_unassigned_one()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var mine = await CreateAs(w.Host, w.Root, "DeLucia", w.Lucia);
        var other = await CreateAs(w.Host, w.Root, "DePablo", w.Pablo);

        var denied = await Delete(w.Host, w.Ana, other, "DePablo");
        var accepted = await Delete(w.Host, w.Ana, mine, "DeLucia");

        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (denied.StatusCode, await CodeAsync(denied)));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(SpaceState.Deleting, await StateOf(w.Host, mine));
        Assert.Equal(SpaceState.Active, await StateOf(w.Host, other));
    }

    // Escenario: un Espacio Personal solo lo borra el superadmin (Q67)
    [Fact]
    public async Task A_personal_Space_is_deleted_only_by_the_superadmin()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/users", new { userName = "marta", displayName = "Marta", role = "user" }, w.Root);
        var marta = (await JsonAsync(created)).GetProperty("user").GetProperty("id").GetGuid();
        await AssignAsync(w.Host, new DeviceCloud.Identity.Domain.UserId(w.AnaId), new DeviceCloud.Identity.Domain.UserId(marta));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{marta}/deactivate", null, w.Root)).StatusCode);
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var personal = (await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(marta), default))!;

        var byAdmin = await Delete(w.Host, w.Ana, personal.Id.Value, personal.Name.Value);
        var bySuperadmin = await Delete(w.Host, w.Root, personal.Id.Value, personal.Name.Value);

        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (byAdmin.StatusCode, await CodeAsync(byAdmin)));
        Assert.Equal(HttpStatusCode.Accepted, bySuperadmin.StatusCode);
    }

    // Escenario: el propietario cambia durante el DELETE
    [Fact]
    public async Task A_delete_whose_owner_changes_meanwhile_is_409_and_nothing_is_applied()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var space = await CreateAs(w.Host, w.Root, "DeLucia", w.Lucia);

        await using var holder = new Npgsql.NpgsqlConnection(w.ConnectionString);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await using (var lockRow = new Npgsql.NpgsqlCommand("SELECT 1 FROM storage.spaces WHERE \"Id\" = @id FOR UPDATE", holder, tx))
        {
            lockRow.Parameters.AddWithValue("id", space);
            await lockRow.ExecuteScalarAsync();
        }
        var delete = Delete(w.Host, w.Ana, space, "DeLucia");
        await WaitUntilBlockedAsync(w.ConnectionString);
        Assert.False(delete.IsCompleted);
        await using (var change = new Npgsql.NpgsqlCommand("UPDATE storage.spaces SET \"OwnerUserId\" = @o WHERE \"Id\" = @id", holder, tx))
        {
            change.Parameters.AddWithValue("o", w.Pablo);
            change.Parameters.AddWithValue("id", space);
            await change.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        var response = await delete;

        Assert.Equal((HttpStatusCode.Conflict, "space_owner_changed"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(SpaceState.Active, await StateOf(w.Host, space));
    }

    // Escenario: un admin crea un Espacio de su propiedad
    [Fact]
    public async Task An_admin_creating_a_Space_for_itself_gets_it_assigned_with_origin_created_by_admin()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;

        var space = await CreateAs(w.Host, w.Ana, "Mio", w.AnaId);

        Assert.True(await AssignedToSpaceAsync(w.Host, w.AnaId, space));
        var created = Assert.Single(await AuditAsync(w.Host, "authorization.admin_assignment.created"), a => a.Details.GetProperty("data").TryGetProperty("targetType", out var t) && t.GetString() == "space");
        Assert.Equal(space.ToString(), created.Details.GetProperty("data").GetProperty("targetId").GetString());
        Assert.Equal("created_by_admin", created.Details.GetProperty("data").GetProperty("origin").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Quota(w.Host, w.Ana, space)).StatusCode);
    }

    // Escenario: un Espacio creado por el superadmin no genera asignacion
    [Fact]
    public async Task A_Space_created_by_the_superadmin_creates_no_assignment()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;

        await CreateAs(w.Host, w.Root, "Familia", w.Pablo);

        Assert.DoesNotContain(await AuditAsync(w.Host, "authorization.admin_assignment.created"), a => a.Details.GetProperty("data").TryGetProperty("targetType", out var t) && t.GetString() == "space");
    }

    // Escenarios: reasignar a un no asignado / a un asignado / a uno mismo / sin enumeracion
    [Fact]
    public async Task Reassigning_is_denied_to_an_admin_with_the_code_of_the_destination_and_without_enumerating()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        await CreateAs(w.Host, w.Root, "DeLucia", w.Lucia);
        await AssignAsync(w.Host, new DeviceCloud.Identity.Domain.UserId(w.AnaId), new DeviceCloud.Identity.Domain.UserId(w.Pablo));

        var unassigned = await Reassign(w.Host, w.Ana, w.Lucia, w.Otto);
        var unknown = await Reassign(w.Host, w.Ana, w.Lucia, Guid.NewGuid());
        var assigned = await Reassign(w.Host, w.Ana, w.Lucia, w.Pablo);
        var self = await Reassign(w.Host, w.Ana, w.Lucia, w.AnaId);
        var fromUnassigned = await Reassign(w.Host, w.Ana, w.Otto, w.Pablo);
        var unknownOrigin = await Reassign(w.Host, w.Ana, Guid.NewGuid(), w.Pablo);

        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unassigned.StatusCode, await CodeAsync(unassigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.Forbidden, "owner_change_requires_superadmin"), (assigned.StatusCode, await CodeAsync(assigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "cannot_take_ownership"), (self.StatusCode, await CodeAsync(self)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (fromUnassigned.StatusCode, await CodeAsync(fromUnassigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unknownOrigin.StatusCode, await CodeAsync(unknownOrigin)));
    }

    // Escenario: cuota de usuario
    [Fact]
    public async Task The_quota_of_a_user_needs_the_assignment()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;

        var assigned = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/users/{w.Lucia}/quota", new { quotaBytes = 5L }, w.Ana);
        var unassigned = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/users/{w.Pablo}/quota", new { quotaBytes = 5L }, w.Ana);
        var read = await SendAsync(w.Host, HttpMethod.Get, $"/api/admin/users/{w.Pablo}/storage", null, w.Ana);

        Assert.Equal(HttpStatusCode.NoContent, assigned.StatusCode);
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unassigned.StatusCode, await CodeAsync(unassigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (read.StatusCode, await CodeAsync(read)));
    }

    // Escenario: Token no interactivo
    [Fact]
    public async Task A_non_interactive_token_of_an_admin_gets_interactive_session_required()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var space = await CreateAs(w.Host, w.Root, "DeLucia", w.Lucia);
        var bearer = await w.Host.MintAsync("oauth_client", userId: w.AnaId, role: "admin");

        var quota = await Quota(w.Host, bearer, space);
        var user = await SendAsync(w.Host, HttpMethod.Put, $"/api/admin/users/{w.Lucia}/quota", new { quotaBytes = 5L }, bearer);

        Assert.Equal((HttpStatusCode.Forbidden, "interactive_session_required"), (quota.StatusCode, await CodeAsync(quota)));
        Assert.Equal((HttpStatusCode.Forbidden, "interactive_session_required"), (user.StatusCode, await CodeAsync(user)));
    }

    private static async Task WaitUntilBlockedAsync(string connectionString)
    {
        await using var monitor = new Npgsql.NpgsqlConnection(connectionString);
        await monitor.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()", monitor);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if ((long)(await command.ExecuteScalarAsync())! >= 1)
                return;
            await Task.Delay(50);
        }
        Assert.Fail("No session waited for a lock.");
    }
}
