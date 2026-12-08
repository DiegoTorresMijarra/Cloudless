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
/// Issue 0082: changing the owner of a Space with the E3 rules (authorization.md 7.6, ADR-0023 rule 4), with the real Host, PostgreSQL and the
/// Authorization module (ADR-0017, integration layer).
/// </summary>
public sealed class ChangeSpaceOwnerEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed record World(OidcTestHost Host, string ConnectionString, string Root, string Ana, Guid AnaId, string Lucia, Guid LuciaId, string Pablo, Guid PabloId, Guid Otto, Guid RootId);

    private async Task<World> WorldAsync()
    {
        var database = $"ownerchange_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var cs = fixture.ConnectionStringFor(database);
        var host = await OidcTestHost.StartAsync(cs, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var root = await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var ana = await SeedUserAsync(host, "ana", IdentityRole.Admin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var pablo = await SeedUserAsync(host, "pablo", IdentityRole.User);
        var otto = await SeedUserAsync(host, "otto", IdentityRole.Admin);
        await AssignAsync(host, ana, lucia);
        return new World(host, cs, await LoginAsync(host, "root"), await LoginAsync(host, "ana"), ana.Value, await LoginAsync(host, "lucia"), lucia.Value,
            await LoginAsync(host, "pablo"), pablo.Value, otto.Value, root.Value);
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private static async Task<(Guid Id, Guid RootNode)> CreateAsync(OidcTestHost host, string bearer, string name, Guid owner)
    {
        var response = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = owner }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid());
    }

    private static Task<HttpResponseMessage> ChangeOwner(OidcTestHost host, string bearer, Guid space, Guid owner) =>
        SendAsync(host, HttpMethod.Put, $"/api/spaces/{space}/owner", new { ownerUserId = owner }, bearer);

    private static Task<HttpResponseMessage> Children(OidcTestHost host, string bearer, Guid node) =>
        SendAsync(host, HttpMethod.Get, $"/api/nodes/{node}/children", null, bearer);

    private static Task<HttpResponseMessage> Quota(OidcTestHost host, string bearer, Guid space) =>
        SendAsync(host, HttpMethod.Put, $"/api/spaces/{space}/quota", new { quotaBytes = 500L }, bearer);

    private static async Task<Guid> OwnerOfAsync(OidcTestHost host, Guid space)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().GetAsync(new SpaceId(space), default))!.OwnerUserId.Value;
    }

    private static async Task<List<JsonElement>> AuditAsync(OidcTestHost host, string action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.At).ToListAsync())
            .Select(e => JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data").Clone()).ToList();
    }

    // Escenarios: efecto inmediato, el nuevo propietario es inmune a un deny, el anterior pierde el acceso
    [Fact]
    public async Task The_change_takes_effect_at_once_the_new_owner_is_immune_to_deny_and_the_previous_one_loses_access()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var (space, rootNode) = await CreateAsync(w.Host, w.Root, "Familia", w.LuciaId);
        var deny = await SendAsync(w.Host, HttpMethod.Put, $"/api/nodes/{rootNode}/acl/entries/user/{w.PabloId}", new { allow = Array.Empty<string>(), deny = new[] { "read" } }, w.Lucia);
        Assert.True(deny.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Children(w.Host, w.Pablo, rootNode)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Children(w.Host, w.Lucia, rootNode)).StatusCode);

        var change = await ChangeOwner(w.Host, w.Root, space, w.PabloId);

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Children(w.Host, w.Pablo, rootNode)).StatusCode);
        var previous = await Children(w.Host, w.Lucia, rootNode);
        Assert.Equal((HttpStatusCode.Forbidden, "node_action_denied"), (previous.StatusCode, await CodeAsync(previous)));
        var audit = Assert.Single(await AuditAsync(w.Host, "storage.space.owner_changed"));
        Assert.Equal(w.LuciaId.ToString(), audit.GetProperty("previousOwner").GetString());
        Assert.Equal(w.PabloId.ToString(), audit.GetProperty("owner").GetString());
    }

    // Escenario: el admin del propietario anterior pierde el acceso (Q53)
    [Fact]
    public async Task The_admin_of_the_previous_owner_loses_the_Space_and_gains_it_when_the_new_owner_is_assigned()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var (space, _) = await CreateAsync(w.Host, w.Root, "DeLucia", w.LuciaId);
        Assert.Equal(HttpStatusCode.NoContent, (await Quota(w.Host, w.Ana, space)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ChangeOwner(w.Host, w.Root, space, w.PabloId)).StatusCode);
        var lost = await Quota(w.Host, w.Ana, space);
        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (lost.StatusCode, await CodeAsync(lost)));

        Assert.Equal(HttpStatusCode.NoContent, (await ChangeOwner(w.Host, w.Root, space, w.LuciaId)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Quota(w.Host, w.Ana, space)).StatusCode);
    }

    // Escenarios: Espacio fuera del alcance, a uno mismo, a un asignado (blanqueo), a un no asignado, sin enumeracion
    [Fact]
    public async Task An_admin_is_denied_with_the_code_of_the_reason_audited_and_without_enumerating_users()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var mine = (await CreateAsync(w.Host, w.Root, "DeLucia", w.LuciaId)).Id;
        var foreign = (await CreateAsync(w.Host, w.Root, "DePablo", w.PabloId)).Id;
        var nora = await SeedUserAsync(w.Host, "nora", IdentityRole.User);
        await AssignAsync(w.Host, new DeviceCloud.Identity.Domain.UserId(w.AnaId), nora);

        // One Space per attempt: denials of the same principal on the same target aggregate in a window (audit.md), and each one must be seen.
        var outOfScope = await ChangeOwner(w.Host, w.Ana, foreign, w.LuciaId);
        var self = await ChangeOwner(w.Host, w.Ana, mine, w.AnaId);
        var assigned = await ChangeOwner(w.Host, w.Ana, (await CreateAsync(w.Host, w.Root, "assigned", w.LuciaId)).Id, nora.Value);
        var unassigned = await ChangeOwner(w.Host, w.Ana, (await CreateAsync(w.Host, w.Root, "unassigned", w.LuciaId)).Id, w.RootId);
        var unknown = await ChangeOwner(w.Host, w.Ana, (await CreateAsync(w.Host, w.Root, "unknown", w.LuciaId)).Id, Guid.NewGuid());
        var empty = await ChangeOwner(w.Host, w.Ana, (await CreateAsync(w.Host, w.Root, "empty", w.LuciaId)).Id, Guid.Empty);

        Assert.Equal((HttpStatusCode.Forbidden, "space_not_manageable"), (outOfScope.StatusCode, await CodeAsync(outOfScope)));
        Assert.Equal((HttpStatusCode.Forbidden, "cannot_take_ownership"), (self.StatusCode, await CodeAsync(self)));
        Assert.Equal((HttpStatusCode.Forbidden, "owner_change_requires_superadmin"), (assigned.StatusCode, await CodeAsync(assigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unassigned.StatusCode, await CodeAsync(unassigned)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.Forbidden, "user_not_manageable"), (empty.StatusCode, await CodeAsync(empty)));
        Assert.Equal(w.LuciaId, await OwnerOfAsync(w.Host, mine));
        Assert.Equal(w.PabloId, await OwnerOfAsync(w.Host, foreign));
        var denied = await AuditAsync(w.Host, "storage.access.denied");
        Assert.Equal(["space_not_manageable", "cannot_take_ownership", "owner_change_requires_superadmin", "user_not_manageable", "user_not_manageable", "user_not_manageable"],
            denied.Select(d => d.GetProperty("error").GetString()!).ToArray());
        Assert.All(denied, d => Assert.Equal("owner", d.GetProperty("operation").GetString()));
        Assert.Empty(await AuditAsync(w.Host, "storage.space.owner_changed"));
    }

    // Escenarios: el superadmin se nombra propietario; un Espacio Personal no cambia de propietario
    [Fact]
    public async Task The_superadmin_can_take_ownership_and_a_personal_Space_cannot_change_owner()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var (space, _) = await CreateAsync(w.Host, w.Root, "Familia", w.LuciaId);
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/admin/users", new { userName = "marta", displayName = "Marta", role = "user" }, w.Root);
        var marta = (await JsonAsync(created)).GetProperty("user").GetProperty("id").GetGuid();
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var personal = (await scope.ServiceProvider.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(marta), default))!;

        var self = await ChangeOwner(w.Host, w.Root, space, w.RootId);
        var fixedOwner = await ChangeOwner(w.Host, w.Root, personal.Id.Value, w.PabloId);

        Assert.Equal(HttpStatusCode.NoContent, self.StatusCode);
        Assert.Equal(w.RootId, await OwnerOfAsync(w.Host, space));
        Assert.Equal((HttpStatusCode.Conflict, "personal_space_owner_fixed"), (fixedOwner.StatusCode, await CodeAsync(fixedOwner)));
    }

    // Escenario: dos cambios de propietario a la vez; el segundo recibe 409 y no aplica nada
    [Fact]
    public async Task Two_simultaneous_changes_apply_one_and_the_other_is_409_space_owner_changed()
    {
        var w = await WorldAsync();
        await using var _ = w.Host;
        var (space, _) = await CreateAsync(w.Host, w.Root, "DeLucia", w.LuciaId);

        await using var holder = new Npgsql.NpgsqlConnection(w.ConnectionString);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await using (var lockRow = new Npgsql.NpgsqlCommand("SELECT 1 FROM storage.spaces WHERE \"Id\" = @id FOR UPDATE", holder, tx))
        {
            lockRow.Parameters.AddWithValue("id", space);
            await lockRow.ExecuteScalarAsync();
        }
        var toPablo = ChangeOwner(w.Host, w.Root, space, w.PabloId);
        var toOtto = ChangeOwner(w.Host, w.Root, space, w.Otto);
        await WaitUntilBlockedAsync(w.ConnectionString, 2);
        Assert.False(toPablo.IsCompleted || toOtto.IsCompleted);
        await tx.CommitAsync();
        var responses = await Task.WhenAll(toPablo, toOtto);

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        var loser = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("space_owner_changed", await CodeAsync(loser));
        var winnerOwner = ReferenceEquals(winner, responses[0]) ? w.PabloId : w.Otto;
        Assert.Equal(winnerOwner, await OwnerOfAsync(w.Host, space));
        Assert.Single(await AuditAsync(w.Host, "storage.space.owner_changed"));
    }

    private static async Task WaitUntilBlockedAsync(string connectionString, int sessions)
    {
        await using var monitor = new Npgsql.NpgsqlConnection(connectionString);
        await monitor.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND pid <> pg_backend_pid()", monitor);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if ((long)(await command.ExecuteScalarAsync())! >= sessions)
                return;
            await Task.Delay(50);
        }
        Assert.Fail("Not enough sessions waited for a lock.");
    }
}
