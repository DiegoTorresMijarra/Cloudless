using System.Net;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Storage;

/// <summary>Issue 0062: <c>DELETE /api/trash/{nodeId}</c> and <c>POST /api/spaces/{id}/trash/empty</c> with the real Host and PostgreSQL.</summary>
public sealed class TrashPurgeEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"purge_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private sealed record World(OidcTestHost Host, string Bearer, Guid Space, Guid Root, Guid User);

    private static async Task<World> LuciaAsync(OidcTestHost host)
    {
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", IdentityRole.User);
        var admin = await LoginAsync(host, "root");
        var created = await SendAsync(host, HttpMethod.Post, "/api/spaces", new { name = "Lucía", ownerUserId = lucia.Value }, admin);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        return new World(host, await LoginAsync(host, "lucia"), body.GetProperty("id").GetGuid(), body.GetProperty("rootNodeId").GetGuid(), lucia.Value);
    }

    private static async Task<Guid> TrashedFolderAsync(World w, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, $"/api/nodes/{w.Root}/folders", new { name }, w.Bearer);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await JsonAsync(created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/nodes/{id}", null, w.Bearer)).StatusCode);
        return id;
    }

    private static async Task<string> TokenAsync(OidcTestHost host, Guid user, Guid scopeNode, params string[] actions)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), new UserId(user), TokenKind.ApiKey, "limitado", generated.Prefix, generated.Hash,
                TokenScope.Create([scopeNode], actions), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    // Escenarios: purga manual con confirmacion (204), sin confirmacion (409), fuera de la papelera (409)
    [Fact]
    public async Task Purging_a_trash_root_needs_confirmation_and_answers_204()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var folder = await TrashedFolderAsync(w, "Fotos");

        var without = await SendAsync(host, HttpMethod.Delete, $"/api/trash/{folder}", null, w.Bearer);
        Assert.Equal(HttpStatusCode.Conflict, without.StatusCode);
        Assert.Equal("confirmation_required", await CodeAsync(without));

        var purged = await SendAsync(host, HttpMethod.Delete, $"/api/trash/{folder}", new { confirm = true }, w.Bearer);
        Assert.Equal(HttpStatusCode.NoContent, purged.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{folder}", null, w.Bearer)).StatusCode);

        var again = await SendAsync(host, HttpMethod.Delete, $"/api/trash/{folder}", new { confirm = true }, w.Bearer);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    // Escenario: una carpeta activa no se purga
    [Fact]
    public async Task Purging_a_node_that_is_not_in_the_trash_answers_409()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var created = await SendAsync(host, HttpMethod.Post, $"/api/nodes/{w.Root}/folders", new { name = "Viva" }, w.Bearer);
        var id = (await JsonAsync(created)).GetProperty("id").GetGuid();

        var response = await SendAsync(host, HttpMethod.Delete, $"/api/trash/{id}", new { confirm = true }, w.Bearer);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("not_in_trash", await CodeAsync(response));
    }

    // Escenario: vaciar la papelera de un Espacio (200 {purgedRoots})
    [Fact]
    public async Task Emptying_the_trash_answers_200_with_the_purged_roots()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var a = await TrashedFolderAsync(w, "A");
        var b = await TrashedFolderAsync(w, "B");

        var without = await SendAsync(host, HttpMethod.Post, $"/api/spaces/{w.Space}/trash/empty", null, w.Bearer);
        Assert.Equal(HttpStatusCode.Conflict, without.StatusCode);
        Assert.Equal("confirmation_required", await CodeAsync(without));

        var emptied = await SendAsync(host, HttpMethod.Post, $"/api/spaces/{w.Space}/trash/empty", new { confirm = true }, w.Bearer);

        Assert.Equal(HttpStatusCode.OK, emptied.StatusCode);
        Assert.Equal(2, (await JsonAsync(emptied)).GetProperty("purgedRoots").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{a}", null, w.Bearer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Get, $"/api/nodes/{b}", null, w.Bearer)).StatusCode);
    }

    // Escenario: la purga de caducados es un mantenimiento invocable (kind trash-purge)
    [Fact]
    public async Task The_trash_purge_maintenance_kind_is_accepted()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var admin = await LoginAsync(host, "root");

        var run = await SendAsync(host, HttpMethod.Post, "/api/admin/storage/maintenance/trash-purge", null, admin);

        Assert.Equal(HttpStatusCode.Accepted, run.StatusCode);
    }

    // Escenario: un Token con read y delete no puede vaciar la papelera (hace falta admin)
    [Fact]
    public async Task A_token_with_read_and_delete_cannot_empty_the_trash()
    {
        await using var host = await StartAsync();
        var w = await LuciaAsync(host);
        var folder = await TrashedFolderAsync(w, "Fotos");
        var limited = await TokenAsync(host, UserOf(w), w.Root, "read", "delete");

        var response = await SendAsync(host, HttpMethod.Post, $"/api/spaces/{w.Space}/trash/empty", new { confirm = true }, limited);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("node_action_denied", await CodeAsync(response));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash", null, w.Bearer)).StatusCode);
        Assert.Contains(folder.ToString(), await (await SendAsync(host, HttpMethod.Get, $"/api/spaces/{w.Space}/trash", null, w.Bearer)).Content.ReadAsStringAsync());
    }

    private static Guid UserOf(World w) => w.User;
}
