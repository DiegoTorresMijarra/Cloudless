using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0026: listing, detail, profile edit and change of role over HTTP with PostgreSQL, real login and real OpenIddict (ADR-0017,
/// integration layer). The actors log in for real: the harness tokens carry no Session stamp.
/// </summary>
public sealed class UserManagementFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"usermgmt_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
    }

    private static Task<HttpResponseMessage> GetAsync(OidcTestHost host, string path, string? bearer) => SendAsync(host, HttpMethod.Get, path, null, bearer);
    private static Task<HttpResponseMessage> PutRoleAsync(OidcTestHost host, Guid id, string role, string? bearer) =>
        SendAsync(host, HttpMethod.Put, $"/api/admin/users/{id}/role", new { role }, bearer);
    private static Task<HttpResponseMessage> PatchAsync(OidcTestHost host, Guid id, string displayName, string? bearer) =>
        SendAsync(host, HttpMethod.Patch, $"/api/admin/users/{id}", new { displayName }, bearer);

    private static string[] Names(IEnumerable<JsonElement> users) => [.. users.Select(u => u.GetProperty("userName").GetString()!)];
    private static string[] Names(JsonElement array) => Names(array.EnumerateArray());

    private static async Task<string> CodeAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("code").GetString()!;

    private sealed record AuditRow(string Action, string Outcome, string? TargetId, string DetailsJson);

    private static async Task<List<AuditRow>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement;
            return new AuditRow(e.Action, json.GetProperty("outcome").GetString()!, json.TryGetProperty("targetId", out var t) ? t.GetString() : null, e.DetailsJson);
        }).ToList();
    }

    private static async Task<User> LoadAsync(OidcTestHost host, UserId id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetAsync(id, CancellationToken.None))!;
    }

    // Escenario: el superadmin promueve a admin
    [Fact]
    public async Task The_superadmin_promotes_lucia_and_her_pwa_session_is_revoked_and_it_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var rootBearer = await LoginAsync(host, "root");
        var luciaTokens = await LoginSessionAsync(host, "lucia");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, "/api/me", luciaTokens.AccessToken)).StatusCode);

        var response = await PutRoleAsync(host, lucia.Value, "admin", rootBearer);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(GlobalRole.Admin, (await LoadAsync(host, lucia)).Role);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(host, "/api/me", luciaTokens.AccessToken)).StatusCode); // access token dead at once
        using var browser = host.Browser();
        var refresh = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-pwa", ["refresh_token"] = luciaTokens.RefreshToken,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
        Assert.Equal("invalid_grant", (await JsonAsync(refresh)).GetProperty("error").GetString());
        var audit = Assert.Single(await AuditAsync(host), a => a.Action == "identity.user.role_changed");
        Assert.Equal("Succeeded", audit.Outcome);
        Assert.Equal(lucia.Value.ToString(), audit.TargetId);

        var again = await LoginAsync(host, "lucia"); // a new login carries the new role
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(host, "/api/admin/users", again)).StatusCode);
    }

    // Escenario: un admin intenta cambiar un rol
    [Fact]
    public async Task An_admin_changing_a_role_is_403_and_identity_access_denied_is_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);

        var response = await PutRoleAsync(host, pepe.Value, "admin", await LoginAsync(host, "ana"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(response));
        Assert.Equal(GlobalRole.User, (await LoadAsync(host, pepe)).Role);
        var denied = Assert.Single(await AuditAsync(host), a => a.Action == "identity.access.denied");
        Assert.Equal("Denied", denied.Outcome);
        Assert.Equal("user.change_role", JsonDocument.Parse(denied.DetailsJson).RootElement.GetProperty("data").GetProperty("operation").GetString());
    }

    // Escenario: un admin edita a un admin
    [Fact]
    public async Task An_admin_editing_another_admin_is_403_user_not_manageable_but_edits_a_user()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var berta = await SeedUserAsync(host, "berta", GlobalRole.Admin);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, pepe);
        var bearer = await LoginAsync(host, "ana");

        var denied = await PatchAsync(host, berta.Value, "Berta Nueva", bearer);
        var allowed = await PatchAsync(host, pepe.Value, "Pepe Nuevo", bearer);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(denied));
        Assert.Equal("Persona berta", (await LoadAsync(host, berta)).DisplayName);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        Assert.Equal("Pepe Nuevo", (await LoadAsync(host, pepe)).DisplayName);
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.access.denied");
    }

    [Fact]
    public async Task A_user_edits_their_own_profile_but_not_someone_elses_and_a_bad_name_is_400()
    {
        await using var host = await StartAsync();
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        var ana = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var bearer = await LoginAsync(host, "pepe");

        Assert.Equal(HttpStatusCode.NoContent, (await PatchAsync(host, pepe.Value, "Pepe Pérez", bearer)).StatusCode);
        Assert.Equal("Pepe Pérez", (await LoadAsync(host, pepe)).DisplayName);
        var other = await PatchAsync(host, ana.Value, "Hackeada", bearer);
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal("user_not_manageable", await CodeAsync(other));
        var bad = await PatchAsync(host, pepe.Value, "   ", bearer);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("invalid_display_name", await CodeAsync(bad));
    }

    // Escenario: cambiarse el propio rol
    [Fact]
    public async Task A_lone_superadmin_demoting_themselves_is_409_cannot_change_own_role_and_stays_superadmin()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);

        var response = await PutRoleAsync(host, root.Value, "admin", await LoginAsync(host, "root"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("cannot_change_own_role", await CodeAsync(response));
        Assert.Equal(GlobalRole.Superadmin, (await LoadAsync(host, root)).Role);
    }

    [Fact]
    public async Task One_of_two_superadmins_changing_their_own_role_is_409_cannot_change_own_role()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        await SeedUserAsync(host, "root2", GlobalRole.Superadmin);

        var response = await PutRoleAsync(host, root.Value, "user", await LoginAsync(host, "root"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("cannot_change_own_role", await CodeAsync(response));
        Assert.Equal(GlobalRole.Superadmin, (await LoadAsync(host, root)).Role);
    }

    // Escenario: invariante del último superadmin, también bajo concurrencia
    [Fact]
    public async Task Two_superadmins_demoting_each_other_at_once_leave_exactly_one_superadmin_active()
    {
        await using var host = await StartAsync();
        var a = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var b = await SeedUserAsync(host, "root2", GlobalRole.Superadmin);
        var bearerA = await LoginAsync(host, "root");
        var bearerB = await LoginAsync(host, "root2");

        var results = await Task.WhenAll(PutRoleAsync(host, b.Value, "admin", bearerA), PutRoleAsync(host, a.Value, "admin", bearerB));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.DoesNotContain(results, r => r.StatusCode == HttpStatusCode.InternalServerError);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IUserRepository>().CountActiveByRoleAsync(GlobalRole.Superadmin, CancellationToken.None));
    }

    [Fact]
    public async Task Changing_a_role_with_an_invalid_role_or_for_an_unknown_user_is_400_and_404_and_a_user_gets_403()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        var bearer = await LoginAsync(host, "root");

        var invalid = await PutRoleAsync(host, pepe.Value, "dios", bearer);
        var unknown = await PutRoleAsync(host, Guid.NewGuid(), "admin", bearer);
        var asUser = await PutRoleAsync(host, pepe.Value, "admin", await LoginAsync(host, "pepe"));

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_role"), (invalid.StatusCode, await CodeAsync(invalid)));
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
    }

    [Fact]
    public async Task A_device_principal_of_a_superadmin_cannot_change_roles_and_without_token_it_is_401()
    {
        await using var host = await StartAsync();
        var root = await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        var bearer = await host.MintAsync("device", userId: root.Value, deviceId: Guid.NewGuid(), role: "superadmin");

        var response = await PutRoleAsync(host, pepe.Value, "admin", bearer);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_kind_not_allowed", await CodeAsync(response));
        Assert.Equal(GlobalRole.User, (await LoadAsync(host, pepe)).Role);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutRoleAsync(host, pepe.Value, "admin", null)).StatusCode);
    }

    // Escenarios: listados
    [Fact]
    public async Task A_user_listing_users_is_403()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "pepe", GlobalRole.User);

        var response = await GetAsync(host, "/api/admin/users", await LoginAsync(host, "pepe"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("insufficient_role", await CodeAsync(response));
    }

    [Fact]
    public async Task An_admin_lists_all_users_with_role_and_status_and_no_credential_data_and_the_filters_work()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var pepeId = await SeedUserAsync(host, "pepe", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, pepeId);
        var bearer = await LoginAsync(host, "ana");
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(host, HttpMethod.Post, "/api/admin/users",
            new { userName = "lucia", displayName = "Lucía", role = "user" }, bearer)).StatusCode);

        var all = await GetAsync(host, "/api/admin/users", bearer);
        var admins = await GetAsync(host, "/api/admin/users?role=admin", bearer);
        var pending = await GetAsync(host, "/api/admin/users?status=pendingactivation", bearer);
        var search = await GetAsync(host, "/api/admin/users?q=PEP", bearer);
        var badRole = await GetAsync(host, "/api/admin/users?role=dios", bearer);

        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        var raw = await all.Content.ReadAsStringAsync();
        var users = JsonDocument.Parse(raw).RootElement.EnumerateArray().ToList();
        Assert.Equal(["lucia", "pepe"], Names(users).Order().ToArray());
        Assert.Equal("user", users.Single(u => u.GetProperty("userName").GetString() == "pepe").GetProperty("role").GetString());
        Assert.Equal("pendingactivation", users.Single(u => u.GetProperty("userName").GetString() == "lucia").GetProperty("status").GetString());
        Assert.DoesNotContain("argon", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stamp", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Names(await JsonAsync(admins)));
        Assert.Equal(["lucia"], Names(await JsonAsync(pending)));
        Assert.Equal(["pepe"], Names(await JsonAsync(search)));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_role"), (badRole.StatusCode, await CodeAsync(badRole)));
    }

    // UserDetail: bloqueo y recuento de Dispositivos y Tokens activos
    [Fact]
    public async Task The_detail_shows_the_lock_state_and_the_count_of_active_devices_and_tokens()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var pepe = await SeedUserAsync(host, "pepe", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, pepe);
        var now = DateTimeOffset.UtcNow;
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var devices = scope.ServiceProvider.GetRequiredService<IDeviceRepository>();
            await devices.AddAsync(Device.Link(DeviceId.New(), pepe, "Portátil", DevicePlatform.Linux, SessionId.New(), now), CancellationToken.None);
            var revoked = Device.Link(DeviceId.New(), pepe, "Viejo", DevicePlatform.Windows, SessionId.New(), now);
            await devices.AddAsync(revoked, CancellationToken.None);
            revoked.Revoke(pepe, now);
            await devices.UpdateAsync(revoked, CancellationToken.None);
            var tokens = scope.ServiceProvider.GetRequiredService<ITokenStore>();
            var scopeOfToken = TokenScope.Create([Guid.NewGuid()], ["read"]);
            await tokens.AddAsync(Token.Issue(TokenId.New(), pepe, TokenKind.ApiKey, "ci", Samples.NewPrefix(), Samples.NewHash(), scopeOfToken, now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            var gone = Token.Issue(TokenId.New(), pepe, TokenKind.ApiKey, "old", Samples.NewPrefix(), Samples.NewHash(), scopeOfToken, now, now.AddDays(30), TimeSpan.FromDays(365));
            await tokens.AddAsync(gone, CancellationToken.None);
            gone.Revoke(pepe, now);
            await tokens.UpdateAsync(gone, CancellationToken.None);
        }

        var bearer = await LoginAsync(host, "ana");
        var detail = await JsonAsync(await GetAsync(host, $"/api/admin/users/{pepe.Value}", bearer));

        Assert.Equal("pepe", detail.GetProperty("userName").GetString());
        Assert.Equal("user", detail.GetProperty("role").GetString());
        Assert.False(detail.GetProperty("locked").GetBoolean());
        Assert.Equal(1, detail.GetProperty("activeDevices").GetInt32());
        Assert.Equal(1, detail.GetProperty("activeTokens").GetInt32());

        using var browser = host.Browser();
        for (var i = 0; i < User.LockoutThreshold; i++) await LoginAttemptAsync(browser, "pepe", "incorrecta incorrecta");
        var locked = await JsonAsync(await GetAsync(host, $"/api/admin/users/{pepe.Value}", bearer));
        Assert.True(locked.GetProperty("locked").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, locked.GetProperty("lockoutEndsAt").ValueKind);
    }

    // Issue 0036: el listado trae el indicador de bloqueo
    [Fact]
    public async Task The_listing_marks_a_user_locked_after_failed_logins_and_the_rest_unlocked()
    {
        await using var host = await StartAsync();
        var anaId = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        var pepeId = await SeedUserAsync(host, "pepe", GlobalRole.User);
        await IdentityHttp.AssignAsync(host, anaId, pepeId);
        var bearer = await LoginAsync(host, "ana");

        var before = (await JsonAsync(await GetAsync(host, "/api/admin/users", bearer))).EnumerateArray().ToList();
        Assert.All(before, u => Assert.False(u.GetProperty("locked").GetBoolean()));

        using var browser = host.Browser();
        for (var i = 0; i < User.LockoutThreshold; i++) await LoginAttemptAsync(browser, "pepe", "incorrecta incorrecta");
        var after = (await JsonAsync(await GetAsync(host, "/api/admin/users", bearer))).EnumerateArray().ToList();

        Assert.True(after.Single(u => u.GetProperty("userName").GetString() == "pepe").GetProperty("locked").GetBoolean());
    }

    [Fact]
    public async Task The_detail_of_an_unknown_user_is_404_and_for_a_user_403()
    {
        await using var host = await StartAsync();
        var ana = await SeedUserAsync(host, "ana", GlobalRole.Admin);
        await SeedUserAsync(host, "pepe", GlobalRole.User);

        var unknown = await GetAsync(host, $"/api/admin/users/{Guid.NewGuid()}", await LoginAsync(host, "ana"));
        var asUser = await GetAsync(host, $"/api/admin/users/{ana.Value}", await LoginAsync(host, "pepe"));

        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
    }
}
