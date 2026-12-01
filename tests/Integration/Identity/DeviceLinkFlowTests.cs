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
using Microsoft.Extensions.Logging;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0028: link a Device with a one-time code over HTTP with PostgreSQL, real login and the real OpenIddict (ADR-0017,
/// integration layer). The user logs in for real: the harness tokens carry no Session stamp.
/// </summary>
public sealed class DeviceLinkFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private async Task<(OidcTestHost Host, AdjustableClock Clock)> StartAsync(string rateLimit = "1000", ILoggerProvider? logs = null)
    {
        var database = $"devicelink_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = rateLimit }, clock: clock, logProvider: logs);
        return (host, clock);
    }

    private static async Task<string> NewCodeAsync(OidcTestHost host, string bearer)
    {
        var response = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("code").GetString()!;
    }

    private static async Task<HttpResponseMessage> LinkAsync(OidcTestHost host, string? code, string? name = "Portátil", string? platform = "linux",
        string grantType = LinkGrant)
    {
        var form = new Dictionary<string, string> { ["grant_type"] = grantType, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api" };
        if (code is not null) form["link_code"] = code;
        if (name is not null) form["device_name"] = name;
        if (platform is not null) form["platform"] = platform;
        return await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(form));
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("error").GetString()!;

    private static async Task<IReadOnlyList<Device>> DevicesAsync(OidcTestHost host, UserId user)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().ListByUserAsync(user, true, CancellationToken.None);
    }

    private static async Task<List<(string Action, string DetailsJson)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync();
        return entries.Select(e => (e.Action, e.DetailsJson)).ToList();
    }

    // Escenario: el código no llega a los registros del servidor
    [Fact]
    public async Task The_link_code_never_reaches_the_server_logs()
    {
        var logs = new CapturingLoggerProvider();
        var (host, _) = await StartAsync(logs: logs);
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));

        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(host, code)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(host, code)).StatusCode);

        var lines = logs.Messages.Select(m => DeviceCloud.Host.Observability.Redactor.RedactText(m)!).ToArray(); // what the console formatter writes
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.DoesNotContain(code.Replace("-", ""), l.Replace("-", ""), StringComparison.OrdinalIgnoreCase));
    }

    // Escenario: vinculación correcta
    [Fact]
    public async Task Diego_links_a_Device_with_his_code_and_gets_tokens_and_a_device_id()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));
        Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}$", code);

        var response = await LinkAsync(host, code.ToLowerInvariant());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.False(string.IsNullOrEmpty(body.GetProperty("refresh_token").GetString()));
        var deviceId = body.GetProperty("device_id").GetGuid();

        var device = Assert.Single(await DevicesAsync(host, diego));
        Assert.Equal(deviceId, device.Id.Value);
        Assert.Equal("Portátil", device.Name);
        Assert.Equal(DevicePlatform.Linux, device.Platform);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.NotNull(device.CredentialId);

        var audit = await AuditAsync(host);
        var linked = Assert.Single(audit, a => a.Action == "identity.device.linked");
        Assert.Contains(deviceId.ToString(), linked.DetailsJson);
        Assert.Single(audit, a => a.Action == "identity.device.link_code_issued");
        Assert.All(audit, a => Assert.DoesNotContain(code.Replace("-", ""), a.DetailsJson, StringComparison.OrdinalIgnoreCase));
    }

    // Final review of E1: the Device Session is dated by the server clock (TimeProvider), like every other Session.
    [Fact]
    public async Task The_Device_Session_is_created_at_the_time_of_the_server_clock()
    {
        var (host, clock) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));
        clock.Advance(TimeSpan.FromMinutes(9)); // the code lives 10 minutes; far enough from the wall clock to tell them apart
        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(host, code)).StatusCode);

        await using var scope = host.Factory.Services.CreateAsyncScope();
        var session = Assert.Single(await scope.ServiceProvider.GetRequiredService<IIdentityProvider>()
            .ListSessionsAsync(new SessionQuery { UserId = diego, Kinds = [DeviceCloud.Identity.Contracts.SessionKind.Device] }, CancellationToken.None));
        Assert.InRange(session.CreatedAt, clock.GetUtcNow().AddMinutes(-1), clock.GetUtcNow());
    }

    [Fact]
    public async Task The_Device_Session_is_the_credential_of_the_Device_and_its_refresh_token_rotates()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var body = await JsonAsync(await LinkAsync(host, await NewCodeAsync(host, await LoginAsync(host, "diego"))));

        var sessions = await SendAsync(host, HttpMethod.Get, "/api/me/sessions", null, await LoginAsync(host, "diego"));
        var device = Assert.Single(await DevicesAsync(host, diego));
        var list = (await JsonAsync(sessions)).EnumerateArray().ToList();
        var session = Assert.Single(list, s => s.GetProperty("kind").GetString() == "device");
        Assert.Equal(device.CredentialId!.Value.Value, session.GetProperty("id").GetGuid());

        var refreshed = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-agent", ["refresh_token"] = body.GetProperty("refresh_token").GetString()!,
        }));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var next = await JsonAsync(refreshed);
        Assert.NotEqual(body.GetProperty("refresh_token").GetString(), next.GetProperty("refresh_token").GetString());
        Assert.Equal(device.Id.Value, next.GetProperty("device_id").GetGuid());
        Assert.Equal(device.CredentialId, (await DevicesAsync(host, diego)).Single().CredentialId);
    }

    // Escenario: código usado dos veces
    [Fact]
    public async Task A_code_that_was_already_redeemed_is_invalid_grant_and_creates_no_Device()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));
        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(host, code)).StatusCode);

        var second = await LinkAsync(host, code, "Otro");

        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(second));
        Assert.Equal("Portátil", Assert.Single(await DevicesAsync(host, diego)).Name);
    }

    // Escenario: código caducado o sustituido
    [Fact]
    public async Task An_expired_a_replaced_and_a_made_up_code_are_all_the_same_invalid_grant()
    {
        var (host, clock) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var bearer = await LoginAsync(host, "diego");
        var replaced = await NewCodeAsync(host, bearer);
        var current = await NewCodeAsync(host, bearer);

        var fromReplaced = await LinkAsync(host, replaced);
        var made = await LinkAsync(host, "ZZZZ-ZZZZ");
        clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await LinkAsync(host, current);

        foreach (var response in new[] { fromReplaced, made, expired })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_grant", await ErrorAsync(response));
        }
        Assert.Empty(await DevicesAsync(host, diego));
    }

    // Escenario: canje concurrente
    [Fact]
    public async Task Eight_agents_redeeming_the_same_code_at_once_produce_one_credential_and_one_Device()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => LinkAsync(host, code, $"Equipo {i}")));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
            Assert.Equal("invalid_grant", await ErrorAsync(loser));
        var device = Assert.Single(await DevicesAsync(host, diego));
        Assert.Equal(DeviceStatus.Active, device.Status);
    }

    // Escenario: generar código sin Sesión interactiva
    [Fact]
    public async Task A_Device_token_cannot_generate_a_link_code_and_the_denial_is_audited()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await JsonAsync(await LinkAsync(host, await NewCodeAsync(host, await LoginAsync(host, "diego"))));

        var response = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, linked.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_kind_not_allowed", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Contains(await AuditAsync(host), a => a.Action == "identity.access.denied");
    }

    [Fact]
    public async Task Without_a_bearer_generating_a_code_is_401()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, null)).StatusCode);
    }

    // Escenario: un Dispositivo no puede gestionar usuarios
    [Fact]
    public async Task A_Device_linked_by_a_superadmin_cannot_create_users()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "root", GlobalRole.Superadmin);
        var linked = await JsonAsync(await LinkAsync(host, await NewCodeAsync(host, await LoginAsync(host, "root"))));

        var response = await SendAsync(host, HttpMethod.Post, "/api/admin/users",
            new { userName = "pepe", displayName = "Pepe", role = "user" }, linked.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_kind_not_allowed", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    // Escenario: plataforma o nombre inválidos
    [Theory]
    [InlineData("Portátil", "ios")]
    [InlineData("Portátil", null)]
    [InlineData("", "linux")]
    [InlineData(null, "linux")]
    public async Task An_invalid_platform_or_name_is_invalid_request_and_the_code_stays_valid(string? name, string? platform)
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));

        var response = await LinkAsync(host, code, name, platform);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await ErrorAsync(response));
        Assert.Empty(await DevicesAsync(host, diego));
        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(host, code)).StatusCode);
    }

    [Fact]
    public async Task A_user_deactivated_after_generating_the_code_cannot_redeem_it()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var code = await NewCodeAsync(host, await LoginAsync(host, "diego"));
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var user = (await users.GetAsync(diego, CancellationToken.None))!;
            user.Deactivate(diego, DateTimeOffset.UtcNow);
            await users.UpdateAsync(user, CancellationToken.None);
        }

        var response = await LinkAsync(host, code);

        Assert.Equal("invalid_grant", await ErrorAsync(response));
        Assert.Empty(await DevicesAsync(host, diego));
    }

    [Fact]
    public async Task A_Device_token_stops_working_when_the_Device_is_revoked()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await JsonAsync(await LinkAsync(host, await NewCodeAsync(host, await LoginAsync(host, "diego"))));
        var access = linked.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, "/api/me", null, access)).StatusCode);

        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var devices = scope.ServiceProvider.GetRequiredService<IDeviceRepository>();
            var device = (await devices.ListByUserAsync(diego, true, CancellationToken.None)).Single();
            device.Revoke(diego, DateTimeOffset.UtcNow);
            await devices.UpdateAsync(device, CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, "/api/me", null, access)).StatusCode);
    }

    // Escenario: fuerza bruta
    [Fact]
    public async Task Beyond_the_limit_the_redemption_answers_429_from_the_same_address()
    {
        var (host, _) = await StartAsync(rateLimit: "3");
        await using var _h = host;

        for (var i = 0; i < 3; i++)
            Assert.Equal("invalid_grant", await ErrorAsync(await LinkAsync(host, "ZZZZ-ZZZZ")));
        var limited = await LinkAsync(host, "ZZZZ-ZZZZ");

        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
    }

    [Fact]
    public async Task The_code_response_is_not_cacheable_and_carries_the_code_and_its_expiry()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var bearer = await LoginAsync(host, "diego");

        var response = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);

        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await JsonAsync(response);
        Assert.True(body.TryGetProperty("expiresAt", out _));
        Assert.Equal(JsonValueKind.String, body.GetProperty("code").ValueKind);
    }
}
