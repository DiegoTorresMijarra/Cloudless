using System.Net;
using System.Text.Json;
using DeviceCloud.Adapters.Identity.OpenIddict.Persistence;
using DeviceCloud.Identity.Application.Login;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.EntityFrameworkCore.Models;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Identity;

/// <summary>
/// Issue 0034, integration layer (ADR-0017): the credential of a Device with the real <c>IIdentityGrantService</c>, PostgreSQL and
/// OpenIddict. The grace of <c>DeviceRefreshReuseLeeway</c> keeps one chain alive, the redemptions of a family are serialized (a
/// barrier inside <c>ValidateSessionAsync</c> measures it) and a Session that is not <c>Device.CredentialId</c> is useless (Q64).
/// </summary>
public sealed class DeviceCredentialFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string LinkGrant = "urn:devicecloud:params:oauth:grant-type:device_link_code";

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Counts how many refreshes are inside <c>ValidateSessionAsync</c> at the same time; each one stays there a while.</summary>
    private sealed class ConcurrencyProbe
    {
        private int _inside;
        public int MaxInside;
        public TimeSpan Hold = TimeSpan.Zero;

        public async Task EnterAsync()
        {
            var now = Interlocked.Increment(ref _inside);
            int seen;
            do seen = MaxInside; while (now > seen && Interlocked.CompareExchange(ref MaxInside, now, seen) != seen);
            await Task.Delay(Hold);
            Interlocked.Decrement(ref _inside);
        }
    }

    private sealed class ProbedGrants(IdentityGrantService inner, ConcurrencyProbe probe) : IIdentityGrantService
    {
        public Task<LiveGrant?> FindLiveGrantAsync(UserId user, ClientId client, CancellationToken ct) => inner.FindLiveGrantAsync(user, client, ct);
        public Task<GrantDecision> AuthenticatePasswordAsync(PasswordLogin login, CancellationToken ct) => inner.AuthenticatePasswordAsync(login, ct);
        public Task<GrantDecision> RedeemDeviceLinkCodeAsync(DeviceLinkRedemption redemption, CancellationToken ct) => inner.RedeemDeviceLinkCodeAsync(redemption, ct);
        public Task<bool> OnDeviceSessionIssuedAsync(DeviceId device, SessionId session, bool relinked, string? sourceAddress, CancellationToken ct) =>
            inner.OnDeviceSessionIssuedAsync(device, session, relinked, sourceAddress, ct);
        public Task OnSessionRefreshedAsync(SessionSubject subject, CancellationToken ct) => inner.OnSessionRefreshedAsync(subject, ct);

        public async Task<GrantDecision> ValidateSessionAsync(SessionSubject subject, CancellationToken ct)
        {
            if (subject.Kind == SessionKind.Device)
                await probe.EnterAsync();
            return await inner.ValidateSessionAsync(subject, ct);
        }

        public Task OnRefreshTokenReuseDetectedAsync(SessionId session, SessionSubject subject, CancellationToken ct) => inner.OnRefreshTokenReuseDetectedAsync(session, subject, ct);
        public Task OnSessionInvalidatedAsync(SessionId session, SessionSubject subject, GrantDenialReason reason, CancellationToken ct) =>
            inner.OnSessionInvalidatedAsync(session, subject, reason, ct);
        public Task OnTokenRevokedAsync(SessionId session, UserId user, CancellationToken ct) => inner.OnTokenRevokedAsync(session, user, ct);
    }

    private async Task<(OidcTestHost Host, AdjustableClock Clock, ConcurrencyProbe Probe)> StartAsync()
    {
        var database = $"devicecred_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var probe = new ConcurrencyProbe();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string>
            {
                ["Identity:RateLimitPerMinute"] = "1000",
                ["Identity:DeviceRefreshReuseLeeway"] = "00:00:10",
                ["Identity:RefreshReuseLeeway"] = "00:00:00",
            },
            clock: clock,
            configureServices: services =>
            {
                services.AddScoped<IdentityGrantService>();
                services.AddScoped<IIdentityGrantService>(sp => new ProbedGrants(sp.GetRequiredService<IdentityGrantService>(), probe));
            });
        return (host, clock, probe);
    }

    private static async Task<JsonElement> LinkNewDeviceAsync(OidcTestHost host, string userName)
    {
        var bearer = await LoginAsync(host, userName);
        var codeResponse = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);
        Assert.Equal(HttpStatusCode.Created, codeResponse.StatusCode);
        var code = (await JsonAsync(codeResponse)).GetProperty("code").GetString()!;
        var response = await host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = LinkGrant, ["client_id"] = "devicecloud-agent", ["scope"] = "offline_access dc.api",
            ["link_code"] = code, ["device_name"] = "Portátil", ["platform"] = "linux",
        }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static Task<HttpResponseMessage> RefreshAsync(OidcTestHost host, string refreshToken) =>
        host.SecureClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "devicecloud-agent", ["refresh_token"] = refreshToken,
        }));

    private static async Task<JsonElement> RefreshOkAsync(OidcTestHost host, string refreshToken)
    {
        var response = await RefreshAsync(host, refreshToken);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The refresh was refused: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response) => (await JsonAsync(response)).GetProperty("error").GetString()!;

    private static string Refresh(JsonElement tokens) => tokens.GetProperty("refresh_token").GetString()!;
    private static string Access(JsonElement tokens) => tokens.GetProperty("access_token").GetString()!;

    private static async Task<Device> DeviceAsync(OidcTestHost host, Guid id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().GetAsync(new DeviceId(id), CancellationToken.None))!;
    }

    private static async Task<(string Status, List<string> RefreshStatuses)> FamilyAsync(OidcTestHost host, Guid session)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OidcDbContext>();
        var status = await db.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().AsNoTracking().Where(a => a.Id == session).Select(a => a.Status).SingleAsync();
        var refreshes = await db.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().AsNoTracking()
            .Where(t => t.Authorization!.Id == session && t.Type == OpenIddict.Abstractions.OpenIddictConstants.TokenTypeIdentifiers.RefreshToken).Select(t => t.Status!).ToListAsync();
        return (status!, refreshes);
    }

    // Escenario (integración): gracia de un Dispositivo con el IIdentityGrantService real
    [Fact]
    public async Task A_retry_inside_the_grace_gets_new_tokens_and_the_old_successor_is_reuse_that_leaves_the_Device_in_RelinkRequired()
    {
        var (host, clock, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var deviceId = linked.GetProperty("device_id").GetGuid();
        var r1 = Refresh(linked);

        var r2 = Refresh(await RefreshOkAsync(host, r1));
        clock.Advance(TimeSpan.FromSeconds(3));
        var retry = await RefreshOkAsync(host, r1);

        Assert.Equal(DeviceStatus.Active, (await DeviceAsync(host, deviceId)).Status);
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(Access(retry), secure: true)).StatusCode);

        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, r2)));
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, Refresh(retry))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(Access(retry), secure: true)).StatusCode);
        Assert.Equal(DeviceStatus.RelinkRequired, (await DeviceAsync(host, deviceId)).Status);
    }

    // Escenario: dos canjes concurrentes de R1 dentro de la gracia (barrera en el test)
    [Fact]
    public async Task Two_concurrent_retries_of_R1_are_serialized_and_only_the_newest_chain_survives()
    {
        var (host, clock, probe) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var linked = await LinkNewDeviceAsync(host, "diego");
        var session = (await DeviceAsync(host, linked.GetProperty("device_id").GetGuid())).CredentialId!.Value.Value;
        var r1 = Refresh(linked);
        await RefreshOkAsync(host, r1);
        clock.Advance(TimeSpan.FromSeconds(2));

        probe.Hold = TimeSpan.FromMilliseconds(400);
        var responses = await Task.WhenAll(RefreshOkAsync(host, r1), RefreshOkAsync(host, r1));
        probe.Hold = TimeSpan.Zero;

        Assert.Equal(1, probe.MaxInside);
        Assert.NotEqual(Refresh(responses[0]), Refresh(responses[1]));
        var (status, refreshes) = await FamilyAsync(host, session);
        Assert.Equal("valid", status);
        // R1, R2 and the two retries: only the newest retry is still valid; the others are redeemed, none revoked.
        Assert.Equal(4, refreshes.Count);
        Assert.Equal(1, refreshes.Count(s => s == "valid"));
        Assert.Equal(3, refreshes.Count(s => s == "redeemed"));
    }

    // Escenario: una Sesión que no es la vigente del Dispositivo no sirve (Q64)
    [Fact]
    public async Task A_Session_that_is_not_the_credential_of_its_Device_gets_401_and_invalid_grant_but_linking_is_not_affected()
    {
        var (host, _, _) = await StartAsync();
        await using var _h = host;
        await SeedUserAsync(host, "diego", GlobalRole.User);
        var forAccess = await LinkNewDeviceAsync(host, "diego");
        var forRefresh = await LinkNewDeviceAsync(host, "diego");
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(Access(forAccess), secure: true)).StatusCode);

        // The Device now names another Session (S2) as its credential; S3, the one these tokens belong to, is not revoked.
        await using (var scope = host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var ids = new[] { forAccess.GetProperty("device_id").GetGuid(), forRefresh.GetProperty("device_id").GetGuid() }.Select(i => new DeviceId(i)).ToList();
            var other = SessionId.New();
            Assert.Equal(2, await db.Devices.Where(d => ids.Contains(d.Id)).ExecuteUpdateAsync(s => s.SetProperty(d => d.CredentialId, (SessionId?)other)));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetPrincipalAsync(Access(forAccess), secure: true)).StatusCode);
        Assert.Equal("invalid_grant", await ErrorAsync(await RefreshAsync(host, Refresh(forRefresh))));

        // The link grant does not check it: a new Device links and its tokens work (its Session is its credential).
        var fresh = await LinkNewDeviceAsync(host, "diego");
        Assert.Equal(HttpStatusCode.OK, (await host.GetPrincipalAsync(Access(fresh), secure: true)).StatusCode);
        await RefreshOkAsync(host, Refresh(fresh));
    }
}
