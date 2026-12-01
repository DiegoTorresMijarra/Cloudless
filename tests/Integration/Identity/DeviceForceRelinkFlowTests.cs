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
/// Issue 0135 (Q69), integration layer (ADR-0017): <c>POST /api/devices/{id}/force-relink</c> with PostgreSQL, real login and the real
/// OpenIddict. The revocation is effective, the conditional update loses against a reuse_detected that happens in between (a barrier
/// in the Device repository) and the Device is relinked afterwards with the grant of 0028.
/// </summary>
public sealed class DeviceForceRelinkFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>When armed, runs once just before the next conditional clear of a credential (the barrier of the race scenario).</summary>
    private sealed class ClearBarrier
    {
        private Func<Task>? _next;
        public void Arm(Func<Task> action) => _next = action;
        public Func<Task>? Take() => Interlocked.Exchange(ref _next, null);
    }

    private sealed class BarrierDevices(IDeviceRepository inner, ClearBarrier barrier) : IDeviceRepository
    {
        public Task<Device?> GetAsync(DeviceId id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<Device>> ListByUserAsync(UserId userId, bool includeRevoked, CancellationToken ct) => inner.ListByUserAsync(userId, includeRevoked, ct);
        public Task AddAsync(Device device, CancellationToken ct) => inner.AddAsync(device, ct);
        public Task UpdateAsync(Device device, CancellationToken ct) => inner.UpdateAsync(device, ct);
        public Task<bool> TrySetCredentialAsync(DeviceId id, SessionId session, CancellationToken ct) => inner.TrySetCredentialAsync(id, session, ct);
        public Task<bool> TryRelinkAsync(DeviceId id, SessionId session, DateTimeOffset at, CancellationToken ct) => inner.TryRelinkAsync(id, session, at, ct);
        public Task<bool> TryTouchLastSeenAsync(DeviceId id, DateTimeOffset at, CancellationToken ct) => inner.TryTouchLastSeenAsync(id, at, ct);

        public async Task<bool> TryClearCredentialAsync(DeviceId id, SessionId session, CancellationToken ct)
        {
            if (barrier.Take() is { } action)
                await action();
            return await inner.TryClearCredentialAsync(id, session, ct);
        }
    }

    private async Task<(OidcTestHost Host, AdjustableClock Clock, ClearBarrier Barrier)> StartAsync()
    {
        var database = $"forcerelink_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var barrier = new ClearBarrier();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string>
            {
                ["Identity:RateLimitPerMinute"] = "1000",
                ["Identity:DeviceRefreshReuseLeeway"] = "00:00:10",
            },
            clock: clock,
            configureServices: services =>
            {
                var original = services.Last(d => d.ServiceType == typeof(IDeviceRepository));
                services.Remove(original);
                var implementation = original.ImplementationType!;
                services.Add(new ServiceDescriptor(implementation, implementation, original.Lifetime));
                services.Add(new ServiceDescriptor(typeof(IDeviceRepository),
                    sp => new BarrierDevices((IDeviceRepository)sp.GetRequiredService(implementation), barrier), original.Lifetime));
            });
        return (host, clock, barrier);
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

    private static Task<HttpResponseMessage> ForceAsync(OidcTestHost host, Guid deviceId, string? bearer) =>
        SendAsync(host, HttpMethod.Post, $"/api/devices/{deviceId}/force-relink", null, bearer);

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

    // Escenario: forzar la revinculación de un Dispositivo que no llegó a conectarse (Q69)
    [Fact]
    public async Task Diego_forces_relink_204_the_Device_is_listed_relink_required_its_Session_is_revoked_and_it_is_audited()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego"); // the agent "lost" this response: nobody uses these tokens
        var id = linked.GetProperty("device_id").GetGuid();
        var session = (await DeviceAsync(host, id)).CredentialId!.Value.Value;
        var bearer = await LoginAsync(host, "diego");

        var response = await ForceAsync(host, id, bearer);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("relink_required", (await ListedAsync(host, bearer, id)).GetProperty("status").GetString());
        Assert.Null((await DeviceAsync(host, id)).CredentialId);
        Assert.Equal("revoked", await SessionStatusAsync(host, session));
        var forced = Assert.Single(await AuditAsync(host), a => a.Action == "identity.device.relink_forced");
        Assert.Contains(id.ToString(), forced.DetailsJson);
    }

    // Escenario: revincular después sobre el mismo Device
    [Fact]
    public async Task After_force_relink_Diego_relinks_the_same_Device_and_no_new_Device_exists()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var bearer = await LoginAsync(host, "diego");
        Assert.Equal(HttpStatusCode.NoContent, (await ForceAsync(host, id, bearer)).StatusCode);

        var (code, target) = await NewCodeAsync(host, bearer, id);
        var relinked = await LinkAsync(host, code, "Otro nombre", "linux");

        Assert.Equal(id, target);
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var body = await JsonAsync(relinked);
        Assert.Equal(id, body.GetProperty("device_id").GetGuid());
        var device = await DeviceAsync(host, id);
        Assert.Equal(DeviceStatus.Active, device.Status);
        Assert.Equal("Portátil", device.Name);
        Assert.NotNull(device.RelinkedAt);
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            Assert.Single(await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().ListByUserAsync(diego, true, CancellationToken.None));
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(body.GetProperty("access_token").GetString(), secure: true)).StatusCode);
        var audit = await AuditAsync(host);
        Assert.Single(audit, a => a.Action == "identity.device.linked"); // the first link only: relinking publishes no DeviceLinked
        Assert.Single(audit, a => a.Action == "identity.device.relinked");
    }

    // Escenario: la credencial anterior deja de funcionar
    [Fact]
    public async Task After_force_relink_the_old_refresh_token_is_invalid_grant_and_its_access_token_401()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        var access = linked.GetProperty("access_token").GetString();
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(access, secure: true)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ForceAsync(host, id, await LoginAsync(host, "diego"))).StatusCode);

        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, linked.GetProperty("refresh_token").GetString()!)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(access, secure: true)).StatusCode);
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, id)).Status);
    }

    // Escenarios: permiso denegado al admin gestor, al superadmin y a otro usuario
    [Theory]
    [InlineData("ana", GlobalRole.Admin)]
    [InlineData("root", GlobalRole.Superadmin)]
    [InlineData("lucia", GlobalRole.User)]
    public async Task Anyone_but_the_owner_gets_404_device_not_found_audited_and_the_Device_stays_active(string userName, GlobalRole role)
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        await SeedUserAsync(host, userName, role);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();

        var response = await ForceAsync(host, id, await LoginAsync(host, userName));

        await AssertProblemAsync(HttpStatusCode.NotFound, "device_not_found", response);
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, id)).Status);
        var audit = await AuditAsync(host);
        var denied = Assert.Single(audit, a => a.Action == "identity.access.denied");
        Assert.Contains("device.force_relink", denied.DetailsJson);
        Assert.DoesNotContain(audit, a => a.Action == "identity.device.relink_forced");
    }

    // Escenario: sin sesión interactiva
    [Fact]
    public async Task A_Device_gets_403_session_kind_not_allowed_and_a_Token_or_an_OAuthClient_Session_403_interactive_session_required()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        var diego = await SeedUserAsync(host, "diego", GlobalRole.User);
        var id = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var other = await LinkNewDeviceAsync(host, "diego", "Otro");

        var asDevice = await ForceAsync(host, id, other.GetProperty("access_token").GetString());
        var asToken = await ForceAsync(host, id, await SeedTokenAsync(host, diego));
        var asOAuthClient = await ForceAsync(host, id, await host.MintAsync("oauth_client", userId: diego.Value));

        await AssertProblemAsync(HttpStatusCode.Forbidden, "session_kind_not_allowed", asDevice);
        await AssertProblemAsync(HttpStatusCode.Forbidden, "interactive_session_required", asToken);
        await AssertProblemAsync(HttpStatusCode.Forbidden, "interactive_session_required", asOAuthClient);
        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, id)).Status);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.device.relink_forced");
    }

    // Escenario: Dispositivo ya en relink_required o revocado
    [Fact]
    public async Task A_Device_already_in_relink_required_or_revoked_is_409_device_not_active_and_not_audited_as_forced()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var waiting = (await LinkNewDeviceAsync(host, "diego")).GetProperty("device_id").GetGuid();
        var revoked = (await LinkNewDeviceAsync(host, "diego", "Viejo")).GetProperty("device_id").GetGuid();
        var bearer = await LoginAsync(host, "diego");
        await using (var scope = host.Factory.Services.CreateAsyncScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<DeviceCloud.Identity.Infrastructure.Persistence.IdentityDbContext>().Devices
                .Where(d => d.Id == new DeviceId(waiting)).ExecuteUpdateAsync(s => s.SetProperty(d => d.CredentialId, (SessionId?)null)));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host, HttpMethod.Post, $"/api/devices/{revoked}/revoke", null, bearer)).StatusCode);

        var first = await ForceAsync(host, waiting, bearer);
        var second = await ForceAsync(host, revoked, bearer);

        await AssertProblemAsync(HttpStatusCode.Conflict, "device_not_active", first);
        await AssertProblemAsync(HttpStatusCode.Conflict, "device_not_active", second);
        Assert.DoesNotContain(await AuditAsync(host), a => a.Action == "identity.device.relink_forced");
    }

    // Escenario: carrera con una reutilización detectada (barrera entre la lectura y la actualización condicional)
    [Fact]
    public async Task A_reuse_detected_between_the_read_and_the_update_wins_409_device_not_active_and_nothing_is_audited_as_forced()
    {
        var (host, clock, barrier) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var id = linked.GetProperty("device_id").GetGuid();
        var r1 = linked.GetProperty("refresh_token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(host, r1)).StatusCode);
        var bearer = await LoginAsync(host, "diego");

        // Once force-relink has read CredentialId = S1, a thief presents R1 again after the 10 s grace: reuse_detected clears S1 first.
        barrier.Arm(async () =>
        {
            clock.Advance(TimeSpan.FromSeconds(11));
            Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, r1)));
        });
        var response = await ForceAsync(host, id, bearer);

        await AssertProblemAsync(HttpStatusCode.Conflict, "device_not_active", response);
        Assert.Null(barrier.Take());
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, id)).Status);
        var audit = await AuditAsync(host);
        Assert.Single(audit, a => a.Action == "identity.session.reuse_detected");
        Assert.DoesNotContain(audit, a => a.Action == "identity.device.relink_forced");
    }
}
