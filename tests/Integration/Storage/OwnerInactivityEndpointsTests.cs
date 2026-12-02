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

/// <summary>Issue 0067: marks of Spaces of deactivated users, with the real Host, the real events of Identity and PostgreSQL.</summary>
public sealed class OwnerInactivityEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<string> NewDatabaseAsync()
    {
        var database = $"inactive_{Guid.NewGuid():N}";
        await using var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres"));
        await admin.OpenAsync();
        await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        return fixture.ConnectionStringFor(database);
    }

    private static Task<OidcTestHost> StartAsync(string connectionString) =>
        OidcTestHost.StartAsync(connectionString, harness: true, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });

    private async Task<OidcTestHost> StartAsync() => await StartAsync(await NewDatabaseAsync());

    private static async Task<T> WithScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private sealed record World(OidcTestHost Host, string Admin, Guid Lucia, Guid Pablo, Space Personal, Guid Trips);

    /// <summary>"lucia" owns her personal Space and "Viajes"; "pablo" is a plain user.</summary>
    private async Task<World> SeedAsync()
    {
        var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var pablo = (await SeedUserAsync(host, "pablo", IdentityRole.User)).Value;
        var personal = (await WithScopeAsync(host, sp => sp.GetRequiredService<PersonalSpaces>().EnsureAsync(lucia, default)))!;
        var admin = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Viajes", ownerUserId = lucia }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new World(host, admin, lucia, pablo, personal, (await JsonAsync(created)).GetProperty("id").GetGuid());
    }

    private static async Task<List<string>> InactiveNamesAsync(OidcTestHost host, string bearer) =>
        (await JsonAsync(await SendAsync(host, HttpMethod.Get, "/api/spaces?ownerInactive=true", null, bearer)))
        .EnumerateArray().Select(e => e.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToList();

    private static Task<HttpResponseMessage> Post(World w, string verb) =>
        SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/{verb}", null, w.Admin);

    private static Task<Space?> GetSpace(OidcTestHost host, Guid id) =>
        WithScopeAsync(host, sp => sp.GetRequiredService<ISpaceRepository>().GetAsync(new SpaceId(id), default));

    // Escenario: desactivar a la propietaria / reactivar
    [Fact]
    public async Task Deactivating_marks_all_her_Spaces_keeps_the_content_and_reactivating_clears_the_marks()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var tripsRoot = (await GetSpace(w.Host, w.Trips))!.RootNodeId;
        var folderId = NodeId.New();
        await WithScopeAsync(w.Host, async sp =>
        {
            var nodes = sp.GetRequiredService<INodeRepository>();
            var parent = (await nodes.GetAsync(tripsRoot, default))!;
            await nodes.AddAsync(Node.CreateChild(folderId, NodeKind.Folder, NodeName.Create("Fotos"), parent, [], 20, null, DateTimeOffset.UtcNow), default);
            return 0;
        });
        var rootNodeBefore = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(w.Personal.RootNodeId, default));

        Assert.Equal(HttpStatusCode.NoContent, (await Post(w, "deactivate")).StatusCode);

        Assert.Equal(["Viajes", "lucia"], await InactiveNamesAsync(w.Host, w.Admin));
        Assert.NotNull((await GetSpace(w.Host, w.Trips))!.OwnerInactiveSince);
        Assert.NotNull((await GetSpace(w.Host, w.Personal.Id.Value))!.OwnerInactiveSince);
        var rootNodeAfter = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(w.Personal.RootNodeId, default));
        Assert.Equal(rootNodeBefore!.Name, rootNodeAfter!.Name);
        Assert.Equal(rootNodeBefore.State, rootNodeAfter.State);
        var folder = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<INodeRepository>().GetAsync(folderId, default));
        Assert.Equal("Fotos", folder!.Name.Value);
        Assert.Equal(tripsRoot, folder.ParentId);
        Assert.Equal(NodeState.Active, folder.State);
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var actions = (await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().ToListAsync()).Select(e => e.Action);
            Assert.Equal(2, actions.Count(a => a == "storage.space.owner_inactive"));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await Post(w, "reactivate")).StatusCode);

        Assert.Empty(await InactiveNamesAsync(w.Host, w.Admin));
        Assert.Null((await GetSpace(w.Host, w.Trips))!.OwnerInactiveSince);
    }

    // Escenario: evento perdido (la reconciliación del arranque del Host)
    [Fact]
    public async Task A_lost_event_is_repaired_by_the_reconciliation_when_the_Host_restarts()
    {
        var database = await NewDatabaseAsync();
        World w;
        await using (var first = await StartAsync(database))
        {
            await SeedUserAsync(first, "root", IdentityRole.Superadmin);
            var lucia = (await SeedUserAsync(first, "lucia", IdentityRole.User)).Value;
            await WithScopeAsync(first, sp => sp.GetRequiredService<PersonalSpaces>().EnsureAsync(lucia, default));
            var admin = await LoginAsync(first, "root");
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(first, HttpMethod.Post, "/api/spaces", new { name = "Viajes", ownerUserId = lucia }, admin)).StatusCode);
            w = new World(first, admin, lucia, Guid.Empty, null!, Guid.Empty);
            await Post(w, "deactivate");
            await WithScopeAsync(first, async sp => // the handler "failed": no marks
            {
                var db = sp.GetRequiredService<DeviceCloud.Storage.Infrastructure.Persistence.StorageDbContext>();
                await db.Database.ExecuteSqlRawAsync("UPDATE storage.spaces SET \"OwnerInactiveSince\" = NULL");
                return 0;
            });
            Assert.Empty(await InactiveNamesAsync(first, admin));
        }

        await using var host = await StartAsync(database);

        Assert.Equal(["Viajes", "lucia"], await InactiveNamesAsync(host, await LoginAsync(host, "root")));
    }

    [Fact]
    public async Task The_reconciliation_repairs_marks_when_called_directly()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        await Post(w, "deactivate");
        await WithScopeAsync(w.Host, async sp =>
        {
            var db = sp.GetRequiredService<DeviceCloud.Storage.Infrastructure.Persistence.StorageDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE storage.spaces SET \"OwnerInactiveSince\" = NULL");
            return 0;
        });

        var changed = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<OwnerInactivity>().ReconcileAsync(default));

        Assert.Equal(2, changed);
    }

    // Escenario: permiso denegado en el listado
    [Fact]
    public async Task A_plain_user_does_not_see_the_inactive_Spaces_of_others()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        await Post(w, "deactivate");

        Assert.Empty(await InactiveNamesAsync(w.Host, await LoginAsync(w.Host, "pablo")));
    }

    // Escenario: una desactivada no opera
    [Fact]
    public async Task A_deactivated_user_with_an_old_token_gets_401_and_nothing_changes()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        var token = await LoginAsync(w.Host, "lucia");
        await Post(w, "deactivate");
        var before = await GetSpace(w.Host, w.Trips);

        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/spaces", null, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var after = await GetSpace(w.Host, w.Trips);
        Assert.Equal(before!.OwnerInactiveSince, after!.OwnerInactiveSince);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
    }

    // Escenario: reactivar sin Espacio personal
    [Fact]
    public async Task Reactivating_without_a_personal_Space_creates_it_right_away()
    {
        var w = await SeedAsync();
        await using var _ = w.Host;
        await Post(w, "deactivate");
        await WithScopeAsync(w.Host, async sp =>
        {
            await sp.GetRequiredService<ISpaceRepository>().RemoveAsync(w.Personal.Id, default);
            return 0;
        });
        Assert.Null(await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(w.Lucia), default)));

        Assert.Equal(HttpStatusCode.NoContent, (await Post(w, "reactivate")).StatusCode);

        var recreated = await WithScopeAsync(w.Host, sp => sp.GetRequiredService<ISpaceRepository>().FindPersonalAsync(new UserId(w.Lucia), default));
        Assert.NotNull(recreated);
        Assert.NotEqual(w.Personal.Id, recreated.Id);
        Assert.Null(recreated.OwnerInactiveSince);
    }
}
