using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Application.Ports;
using DeviceCloud.Storage.Application.Spaces;
using DeviceCloud.Storage.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0068: <c>DELETE /api/spaces/{id}</c> and the background purge, with the real Host, the real policy of Identity and PostgreSQL.</summary>
public sealed class SpaceDeletionEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed record World(OidcTestHost Host, string Root, string Lucia, Guid LuciaId, Guid PersonalId, Guid Trips);

    private async Task<World> SeedAsync()
    {
        var database = $"spacedel_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var personal = (await WithScopeAsync(host, sp => sp.GetRequiredService<PersonalSpaces>().EnsureAsync(lucia, default)))!;
        var root = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Viajes", ownerUserId = lucia }, root);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new World(host, root, await LoginAsync(host, "lucia"), lucia, personal.Id.Value, (await JsonAsync(created)).GetProperty("id").GetGuid());
    }

    private static async Task<T> WithScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static Task<HttpResponseMessage> Delete(World w, Guid space, string? confirmName, string? bearer = null) =>
        SendAsync(w.Host, HttpMethod.Delete, $"/api/spaces/{space}", new { confirmName }, bearer ?? w.Root);

    private static Task<SpaceDeletionResult> PurgeAsync(World w) =>
        WithScopeAsync(w.Host, sp => sp.GetRequiredService<SpaceDeletion>().ProcessAsync(default));

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host) => await WithScopeAsync(host, async sp =>
        (await sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync())
            .Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList());

    // Escenario: eliminar un Espacio compartido (202, desaparece del listado, se purga y se auditan los dos pasos)
    [Fact]
    public async Task Deleting_a_shared_Space_answers_202_hides_it_and_the_purge_removes_it()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;

        var response = await Delete(w, w.Trips, "Viajes");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var listed = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/spaces", null, w.Root))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid());
        Assert.DoesNotContain(w.Trips, listed);
        var detail = await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root);
        Assert.Equal("deleting", (await JsonAsync(detail)).GetProperty("state").GetString());

        var result = await PurgeAsync(w);

        Assert.Equal(1, result.SpacesCompleted);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root)).StatusCode);
        var audit = await AuditAsync(w.Host);
        Assert.Contains(audit, a => a is ("storage.space.deleted", "Succeeded"));
        Assert.Contains(audit, a => a is ("storage.space.deletion_completed", "Succeeded"));
    }

    // Escenario: confirmacion incorrecta
    [Fact]
    public async Task A_wrong_confirmation_answers_400_and_changes_nothing()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;

        var response = await Delete(w, w.Trips, "viajes 2");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("confirmation_mismatch", await CodeAsync(response));
        Assert.Equal("active", (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root))).GetProperty("state").GetString());
    }

    // Escenario: Espacio personal con el propietario activo
    [Fact]
    public async Task A_personal_Space_of_an_active_owner_answers_409_and_one_of_a_deactivated_owner_is_deleted()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;

        var refused = await Delete(w, w.PersonalId, "lucia");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("personal_space_in_use", await CodeAsync(refused));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.LuciaId}/deactivate", null, w.Root)).StatusCode);
        var accepted = await Delete(w, w.PersonalId, "lucia");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(1, (await PurgeAsync(w)).SpacesCompleted);
        Assert.Null(await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().GetAsync(new SpaceId(w.PersonalId), default)));
    }

    // Escenario: operaciones durante la eliminacion
    [Fact]
    public async Task Operations_on_a_Space_being_deleted_answer_409_space_deleting_and_a_second_delete_too()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        Assert.Equal(HttpStatusCode.Accepted, (await Delete(w, w.Trips, "Viajes")).StatusCode);

        var rename = await SendAsync(w.Host, HttpMethod.Patch, $"/api/spaces/{w.Trips}", new { name = "Otro" }, w.Root);
        var quota = await SendAsync(w.Host, HttpMethod.Put, $"/api/spaces/{w.Trips}/quota", new { quotaBytes = 100 }, w.Root);
        var again = await Delete(w, w.Trips, "Viajes");

        foreach (var response in new[] { rename, quota, again })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("space_deleting", await CodeAsync(response));
        }
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task A_user_who_does_not_administer_the_Space_is_denied_and_the_denial_is_audited()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;

        var response = await Delete(w, w.Trips, "Viajes", w.Lucia);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("space_not_manageable", await CodeAsync(response));
        Assert.Equal("active", (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root))).GetProperty("state").GetString());
        Assert.Contains(await AuditAsync(w.Host), a => a is ("storage.access.denied", "Denied"));
    }

    // Escenario (N4 por HTTP): crear carpeta, mover y mandar a la papelera en un Espacio que se elimina dan 409 space_deleting
    [Fact]
    public async Task Creating_a_folder_moving_and_trashing_in_a_Space_being_deleted_answer_409_space_deleting()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var rootNode = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/spaces/{w.Trips}", null, w.Root))).GetProperty("rootNodeId").GetGuid();
        var a = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{rootNode}/folders", new { name = "a" }, w.Root))).GetProperty("id").GetGuid();
        var b = (await JsonAsync(await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{rootNode}/folders", new { name = "b" }, w.Root))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await Delete(w, w.Trips, "Viajes")).StatusCode);

        var create = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{a}/folders", new { name = "dentro" }, w.Root);
        var move = await SendAsync(w.Host, HttpMethod.Patch, $"/api/nodes/{a}", new { parentId = b }, w.Root);
        var trash = await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{a}", null, w.Root);

        foreach (var response in new[] { create, move, trash })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("space_deleting", await CodeAsync(response));
        }
    }
}
