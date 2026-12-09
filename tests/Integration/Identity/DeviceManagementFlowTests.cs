using System.Net;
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
/// Issue 0029: manage, revoke and relink Devices over HTTP with PostgreSQL and the real OpenIddict (ADR-0017, integration layer).
/// Users log in for real; Devices are linked with the 0028 flow.
/// </summary>
public sealed class DeviceManagementFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private async Task<(OidcTestHost Host, AdjustableClock Clock)> StartAsync()
    {
        var database = $"devicemgmt_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" }, clock: clock);
        return (host, clock);
    }

    private static async Task<(string Code, Guid? DeviceId)> NewCodeAsync(OidcTestHost host, string bearer, Guid? deviceId = null)
    {
        var response = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", deviceId is null ? null : new { deviceId }, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("code").GetString()!, body.TryGetProperty("deviceId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetGuid() : null);
    }

    private static Task<HttpResponseMessage> LinkAsync(OidcTestHost host, string code, string name = "Portátil", string platform = "linux") =>
        host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = name, ["platform"] = platform,
        }));

    private static Task<HttpResponseMessage> RefreshAsync(OidcTestHost host, string refreshToken) =>
        host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-agent", ["refresh_token"] = refreshToken,
        }));

    private static async Task<string> ErrorAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("error").GetString()!;

    private static async Task<JsonElement> LinkNewDeviceAsync(OidcTestHost host, string userName, string name = "Portátil")
    {
        var (code, _) = await NewCodeAsync(host, await LoginAsync(host, userName));
        var response = await LinkAsync(host, code, name);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<Device> DeviceAsync(OidcTestHost host, Guid id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().GetAsync(new DeviceId(id), CancellationToken.None))!;
    }

    private static async Task<List<(string Action, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    private static async Task<JsonElement> ListAsync(OidcTestHost host, string bearer, string query = "")
    {
        var response = await SendAsync(host, HttpMethod.Get, "/api/devices" + query, null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task ForceRelinkRequiredAsync(OidcTestHost host, Guid deviceId, string refreshToken)
    {
        // Reuse of a refresh token already redeemed: the legitimate holder rotates, a thief then presents the old one once the
        // grace of a Device retry (DeviceRefreshReuseLeeway, 10 s by default, issue 0034) is over.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(host, refreshToken)).StatusCode);
        ((AdjustableClock)host.Factory.Services.GetRequiredService<TimeProvider>()).Advance(TimeSpan.FromSeconds(11));
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, refreshToken)));
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, deviceId)).Status);
    }

    // Escenario: listar los propios Dispositivos
    [Fact]
    public async Task Diego_lists_his_Devices_and_revoked_ones_only_when_asked()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var kept = await LinkNewDeviceAsync(host, "diego", "Portátil");
        var old = await LinkNewDeviceAsync(host, "diego", "Viejo");
        await LinkNewDeviceAsync(host, "lucia", "De lucia");
        var bearer = await LoginAsync(host, "diego");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{old.GetProperty("device_id").GetGuid()}/revoke", null, bearer)).StatusCode);

        var active = (await ListAsync(host, bearer)).EnumerateArray().ToList();
        var all = (await ListAsync(host, bearer, "?includeRevoked=true")).EnumerateArray().ToList();

        var only = Assert.Single(active);
        Assert.Equal(kept.GetProperty("device_id").GetGuid(), only.GetProperty("id").GetGuid());
        Assert.Equal("active", only.GetProperty("status").GetString());
        Assert.Equal("linux", only.GetProperty("platform").GetString());
        Assert.Equal(2, all.Count);
        Assert.Equal("revoked", all.Single(d => d.GetProperty("name").GetString() == "Viejo").GetProperty("status").GetString());
        Assert.DoesNotContain("credential", only.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_Device_token_cannot_list_or_revoke_Devices()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var access = linked.GetProperty("access_token").GetString()!;

        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Get, "/api/devices", null, access)).StatusCode);
        var revoke = await SendAsync(host, HttpMethod.Post, $"/api/devices/{linked.GetProperty("device_id").GetGuid()}/revoke", null, access);
        Assert.Equal(HttpStatusCode.Forbidden, revoke.StatusCode);
    }

    // Escenario: renombrar
    [Fact]
    public async Task The_owner_renames_a_Device_and_a_bad_name_is_400()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var bearer = await LoginAsync(host, "diego");

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Patch, $"/api/devices/{id}", new { name = "Cocina" }, bearer)).StatusCode);
        var bad = await SendAsync(host, HttpMethod.Patch, $"/api/devices/{id}", new { name = new string('x', 65) }, bearer);

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("Cocina", (await DeviceAsync(host, id)).Name);
    }

    // Escenario: revocar un Dispositivo
    [Fact]
    public async Task Revoking_a_Device_closes_its_Session_at_once_and_is_audited()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        var access = linked.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, access)).StatusCode);

        var revoke = await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, await LoginAsync(host, "diego"));

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/api/me", null, access)).StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, linked.GetProperty("refresh_token").GetString()!)));
        var device = await DeviceAsync(host, id);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.NotNull(device.RevokedAt);
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.revoked");
    }

    // Escenario: revocar dos veces
    [Fact]
    public async Task Revoking_twice_is_409_device_already_revoked()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var bearer = await LoginAsync(host, "diego");
        await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, bearer);

        var again = await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, bearer);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("device_already_revoked", (await JsonAsync(again)).GetProperty("code").GetString());
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.revoked");
    }

    // Escenario: revocar un Dispositivo ajeno sin permiso
    [Fact]
    public async Task Lucia_cannot_revoke_the_Device_of_Diego_she_gets_404_and_the_attempt_is_audited()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();

        var response = await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("device_not_found", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, id)).Status);
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.access.denied");
    }

    // Escenario: un admin revoca el Dispositivo de un user
    [Fact]
    public async Task An_admin_revokes_the_Device_of_a_user_but_not_the_one_of_another_admin()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diegoId = await SeedUserAsync(host, "diego", GlobalRole.User);
        var adminaId = await SeedUserAsync(host, "admina", GlobalRole.Admin);
        await SeedUserAsync(host, "adminb", GlobalRole.Admin);
        await IdentityHttp.AssignAsync(host, adminaId, diegoId); // issue 0080: an admin manages only the users assigned to it
        var ofUser = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var ofAdmin = (await LinkNewDeviceAsync(host, "adminb")).GetProperty("device_id").GetGuid();
        var bearer = await LoginAsync(host, "admina");

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{ofUser}/revoke", null, bearer)).StatusCode);
        var denied = await SendAsync(host, HttpMethod.Post, $"/api/devices/{ofAdmin}/revoke", null, bearer);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("user_not_manageable", (await JsonAsync(denied)).GetProperty("code").GetString());
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, ofAdmin)).Status);
        var listed = (await ListAsync(host, bearer, $"?userId={(await DeviceAsync(host, ofUser)).UserId.Value}&includeRevoked=true")).EnumerateArray().ToList();
        Assert.Equal("revoked", Assert.Single(listed).GetProperty("status").GetString());
    }

    // Escenario: refresh rotatorio de un Dispositivo
    [Fact]
    public async Task Refreshing_updates_LastSeenAt_at_most_once_a_minute()
    {
        var (host, clock) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        Assert.Null((await DeviceAsync(host, id)).LastSeenAt);

        var first = await JsonAsync(await RefreshAsync(host, linked.GetProperty("refresh_token").GetString()!));
        var seen = (await DeviceAsync(host, id)).LastSeenAt;
        clock.Advance(TimeSpan.FromSeconds(20));
        var second = await JsonAsync(await RefreshAsync(host, first.GetProperty("refresh_token").GetString()!));
        var unchanged = (await DeviceAsync(host, id)).LastSeenAt;
        clock.Advance(TimeSpan.FromMinutes(2));
        await RefreshAsync(host, second.GetProperty("refresh_token").GetString()!);
        var later = (await DeviceAsync(host, id)).LastSeenAt;

        Assert.NotNull(seen);
        Assert.Equal(seen, unchanged);
        Assert.True(later > seen);
    }

    // La Sesión de un Dispositivo no depende del SecurityStamp
    [Fact]
    public async Task A_Device_refresh_survives_a_change_of_the_SecurityStamp_but_not_the_deactivation_of_the_user()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetAsync(diego, CancellationToken.None))!;
            user.RegenerateSecurityStamp();
            await users.UpdateAsync(user, CancellationToken.None);
        }

        var refreshed = await RefreshAsync(host, linked.GetProperty("refresh_token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetAsync(diego, CancellationToken.None))!;
            user.Deactivate(diego, DateTimeOffset.UtcNow);
            await users.UpdateAsync(user, CancellationToken.None);
        }

        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, (await JsonAsync(refreshed)).GetProperty("refresh_token").GetString()!)));
    }

    // Escenario: reutilización de la credencial
    [Fact]
    public async Task Reusing_a_refresh_token_leaves_the_Device_in_relink_required_and_audits_it()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();

        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);

        var device = await DeviceAsync(host, id);
        Assert.Null(device.CredentialId);
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.session.reuse_detected");
        var listed = Assert.Single((await ListAsync(host, await LoginAsync(host, "diego"))).EnumerateArray());
        Assert.Equal("relink_required", listed.GetProperty("status").GetString());
    }

    // Escenario: revincular reutiliza el mismo Device (Q34)
    [Fact]
    public async Task Relinking_keeps_the_same_Device_and_its_name_and_publishes_no_second_link()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);
        var bearer = await LoginAsync(host, "diego");

        var (code, deviceId) = await NewCodeAsync(host, bearer, id);
        var relinked = await LinkAsync(host, code, "Nombre ignorado");

        Assert.Equal(id, deviceId);
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var body = await JsonAsync(relinked);
        Assert.Equal(id, body.GetProperty("device_id").GetGuid());
        var device = await DeviceAsync(host, id);
        Assert.Equal("Portátil", device.Name);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.NotNull(device.RelinkedAt);
        Assert.NotNull(device.CredentialId);
        var listed = Assert.Single((await ListAsync(host, bearer, "?includeRevoked=true")).EnumerateArray());
        Assert.Equal("Portátil", listed.GetProperty("name").GetString());
        var audit = await AuditAsync(host);
        Assert.Single(audit, a => a.Action == "identity.device.relinked");
        Assert.Single(audit, a => a.Action == "identity.device.linked");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, body.GetProperty("access_token").GetString())).StatusCode);
    }

    // Escenario: un token de la familia antigua no afecta al Dispositivo revinculado (Q64)
    [Fact]
    public async Task A_token_of_the_old_family_does_not_affect_the_relinked_Device()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        var oldRefresh = linked.GetProperty("refresh_token").GetString()!;
        await ForceRelinkRequiredAsync(host, id, oldRefresh);
        var (code, _) = await NewCodeAsync(host, await LoginAsync(host, "diego"), id);
        var relinked = await JsonAsync(await LinkAsync(host, code));
        var credential = (await DeviceAsync(host, id)).CredentialId;

        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, oldRefresh)));

        var device = await DeviceAsync(host, id);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal(credential, device.CredentialId);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(host, relinked.GetProperty("refresh_token").GetString()!)).StatusCode);
    }

    // Escenario: dos canjes de revinculación a la vez (Q64)
    [Fact]
    public async Task Eight_agents_redeeming_a_relink_code_at_once_leave_one_credential()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);
        var (code, _) = await NewCodeAsync(host, await LoginAsync(host, "diego"), id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => LinkAsync(host, code)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var device = await DeviceAsync(host, id);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.relinked");
    }

    // Escenario: código de revinculación para un Device inexistente / que no está en relink_required / de otro usuario
    [Fact]
    public async Task A_relink_code_is_refused_for_an_unknown_an_active_and_a_foreign_Device()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        await SeedUserAsync(host, "admina", GlobalRole.Admin);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        var diego = await LoginAsync(host, "diego");

        var unknown = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId = Guid.NewGuid() }, diego);
        var active = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId = id }, diego);
        var byLucia = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId = id }, await LoginAsync(host, "lucia"));
        var byAdmin = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", new { deviceId = id }, await LoginAsync(host, "admina"));

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, active.StatusCode);
        Assert.Equal("device_not_relink_required", (await JsonAsync(active)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, byLucia.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byAdmin.StatusCode);
        Assert.Equal(2, (await AuditAsync(host)).Count(a => a.Action == "identity.access.denied"));
    }

    // Escenario: revinculación con otra plataforma / el Device cambia de estado antes del canje
    [Fact]
    public async Task A_relink_code_with_another_platform_or_for_a_Device_revoked_meanwhile_is_invalid_grant()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);
        var bearer = await LoginAsync(host, "diego");
        var (code, _) = await NewCodeAsync(host, bearer, id);

        var wrong = await LinkAsync(host, code, platform: "windows");
        Assert.Equal("invalid_grant", await ErrorAsync(wrong));
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, id)).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, bearer)).StatusCode);
        var late = await LinkAsync(host, code, platform: "linux");

        Assert.Equal("invalid_grant", await ErrorAsync(late));
        Assert.Equal(DeviceStatus.Revoked, (await DeviceAsync(host, id)).Status);
    }

    [Fact]
    public async Task A_relink_code_redeemed_with_the_wrong_platform_stays_valid_for_the_right_one()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);
        var (code, _) = await NewCodeAsync(host, await LoginAsync(host, "diego"), id);

        Assert.Equal("invalid_grant", await ErrorAsync(await LinkAsync(host, code, platform: "android")));

        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(host, code, platform: "linux")).StatusCode);
    }

    // Escenario: revocar invalida el código de revinculación pendiente
    [Fact]
    public async Task Revoking_the_Device_invalidates_its_pending_relink_code()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        await ForceRelinkRequiredAsync(host, id, linked.GetProperty("refresh_token").GetString()!);
        var bearer = await LoginAsync(host, "diego");
        var (code, _) = await NewCodeAsync(host, bearer, id);

        await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/revoke", null, bearer);

        Assert.Equal("invalid_grant", await ErrorAsync(await LinkAsync(host, code)));
    }
}
