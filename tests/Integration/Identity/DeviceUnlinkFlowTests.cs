using System.Net;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.EntityFrameworkCore.Models;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0182, integration layer (ADR-0017): <c>POST /api/devices/me/unlink</c> with PostgreSQL and the real OpenIddict: the Session is
/// revoked, the Device is relinked afterwards on the same id (<c>revoke: false</c>) or is revoked for good (<c>revoke: true</c>).
/// </summary>
public sealed class DeviceUnlinkFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"unlink_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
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

    private static async Task<string> ErrorAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("error").GetString()!;
    }
    private static async Task AssertProblemAsync(HttpStatusCode status, string code, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode); // first: a 204 carries no body to read the code from
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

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

    private static async Task<string> SessionStatusAsync(OidcTestHost host, Guid session)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<OidcDbContext>().Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking()
            .Where(a => a.Id == session).Select(a => a.Status).SingleAsync())!;
    }

    private static async Task<List<(string Action, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    private static async Task<string> SeedTokenAsync(OidcTestHost host, UserId owner)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var generated = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
            Token.Issue(TokenId.New(), owner, TokenKind.ApiKey, "fixture", generated.Prefix, generated.Hash, TokenScope.Create([Guid.NewGuid()], ["read"]),
                now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
        return generated.Secret;
    }

    private static async Task<JsonElement> ListedAsync(OidcTestHost host, string bearer, Guid id)
    {
        var response = await SendAsync(host, HttpMethod.Get, "/api/devices?includeRevoked=true", null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == id);
    }

    private static Task<HttpResponseMessage> UnlinkAsync(OidcTestHost host, string? bearer, bool? revoke = null) =>
        SendAsync(host, HttpMethod.Post, "/api/devices/me/unlink", revoke is null ? null : new { revoke }, bearer);

    private static async Task<(Guid Id, string Access, string Refresh, Guid Session)> LinkedAsync(OidcTestHost host, string userName, string name = "Portátil")
    {
        var linked = await LinkNewDeviceAsync(host, userName, name);
        var id = linked.GetProperty("device_id").GetGuid();
        return (id, linked.GetProperty("access_token").GetString()!, linked.GetProperty("refresh_token").GetString()!,
            (await DeviceAsync(host, id)).CredentialId!.Value.Value);
    }

    // Escenario: desvincular conservando el Dispositivo (revoke false por defecto)
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Unlink_keeping_is_204_relink_required_the_Session_revoked_audited_and_relinkable_on_the_same_Device(bool? revoke)
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var (id, access, refresh, session) = await LinkedAsync(host, "lucia");

        var response = await UnlinkAsync(host, access, revoke);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var bearer = await LoginAsync(host, "lucia");
        Assert.Equal("relink_required", (await ListedAsync(host, bearer, id)).GetProperty("status").GetString());
        Assert.Equal("revoked", await SessionStatusAsync(host, session));
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, refresh)));
        var unlinked = Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.unlinked");
        Assert.Equal("false", JsonDocument.Parse(unlinked.DetailsJson).RootElement.GetProperty("data").GetProperty("revoke").GetString());

        var (code, target) = await NewCodeAsync(host, bearer, id);
        var relinked = await LinkAsync(host, code, "Portátil", "linux");

        Assert.Equal(id, target);
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        Assert.Equal(id, (await JsonAsync(relinked)).GetProperty("device_id").GetGuid());
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, id)).Status);
    }

    // Escenario: desvincular revocando
    [Fact]
    public async Task Unlink_revoking_is_204_the_Device_is_revoked_by_itself_and_its_credential_stops_working()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var (id, access, refresh, session) = await LinkedAsync(host, "lucia");

        var response = await UnlinkAsync(host, access, true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var device = await DeviceAsync(host, id);
        Assert.Equal(DeviceStatus.Revoked, device.Status);
        Assert.Null(device.RevokedByUserId);
        Assert.Equal("revoked", await SessionStatusAsync(host, session));
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, refresh)));
        var audit = await AuditAsync(host);
        var unlinked = Assert.Single(audit, a => a.Action == "identity.device.unlinked");
        Assert.Equal("true", JsonDocument.Parse(unlinked.DetailsJson).RootElement.GetProperty("data").GetProperty("revoke").GetString());
        Assert.DoesNotContain(audit, a => a.Action == "identity.device.revoked");
    }

    // Escenario: la Sesión ya no es la vigente
    [Fact]
    public async Task With_a_Session_that_is_no_longer_current_it_is_401_and_nothing_changes()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var (id, access, _, _) = await LinkedAsync(host, "lucia");
        var bearer = await LoginAsync(host, "lucia");
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(host, HttpMethod.Post, $"/api/devices/{id}/force-relink", null, bearer)).StatusCode);

        var response = await UnlinkAsync(host, access, true);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, id)).Status);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.device.unlinked");
    }

    // Escenario: segunda llamada tras una respuesta perdida (N6)
    [Fact]
    public async Task A_second_call_after_a_lost_response_is_401_and_is_not_audited_again()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var (id, access, _, _) = await LinkedAsync(host, "lucia");
        Assert.Equal(HttpStatusCode.NoContent, (await UnlinkAsync(host, access, false)).StatusCode);

        var second = await UnlinkAsync(host, access, false);

        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, id)).Status);
        Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.unlinked");
    }

    // Escenario: permiso denegado a una Sesión Pwa (y a un Token o una Sesión OAuthClient); sin credencial, 401
    [Fact]
    public async Task A_Pwa_or_OAuthClient_Session_or_a_Token_gets_403_device_session_required_audited_and_nothing_changes()
    {
        await using var host = await StartAsync();
        var lucia = await SeedUserAsync(host, "lucia", GlobalRole.User);
        var (id, _, _, _) = await LinkedAsync(host, "lucia");

        var asPwa = await UnlinkAsync(host, await LoginAsync(host, "lucia"), true);
        var asToken = await UnlinkAsync(host, await SeedTokenAsync(host, lucia));
        var asOAuthClient = await UnlinkAsync(host, await host.MintAsync("oauth_client", userId: lucia.Value));
        var anonymous = await UnlinkAsync(host, null);

        foreach (var response in new[] { asPwa, asToken, asOAuthClient })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("device_session_required", (await JsonAsync(response)).GetProperty("code").GetString());
        }
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, id)).Status);
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var denials = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action == "identity.access.denied").ToListAsync();
        // The Pwa and the OAuthClient attempts are by the same User, so they share one aggregated entry (authorization.md 8.3).
        Assert.Equal(3, denials.Sum(e => e.RepeatCount));
        Assert.All(denials, e =>
        {
            var json = JsonDocument.Parse(e.DetailsJson).RootElement;
            Assert.Equal("Denied", json.GetProperty("outcome").GetString());
            Assert.Equal("device_session_required", json.GetProperty("data").GetProperty("reason").GetString());
            Assert.Equal("device.unlink", json.GetProperty("data").GetProperty("operation").GetString());
        });
    }

    // Escenario: solo su propio Dispositivo
    [Fact]
    public async Task The_agent_of_the_phone_unlinks_only_the_phone()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        var phone = await LinkedAsync(host, "lucia", "Móvil");
        var laptop = await LinkedAsync(host, "lucia");

        Assert.Equal(HttpStatusCode.NoContent, (await UnlinkAsync(host, phone.Access)).StatusCode);

        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, phone.Id)).Status);
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, laptop.Id)).Status);
        Assert.Equal("valid", await SessionStatusAsync(host, laptop.Session));
    }
}
