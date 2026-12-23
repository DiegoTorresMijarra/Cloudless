using System.Net;
using DeviceCloud.Client;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Client;

/// <summary>Issue 0188, integration layer: <c>DeviceCloud.Client</c> against the server in process (OpenIddict and PostgreSQL).</summary>
public sealed class DeviceSessionFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private static readonly Uri Server = new("https://localhost");

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Sink : ICredentialSink
    {
        public DeviceCredential? Stored;
        public Task<DeviceCredential?> LoadAsync(CancellationToken ct) => Task.FromResult(Stored);
        public Task PersistRotatedAsync(DeviceCredential credential, CancellationToken ct) { Stored = credential; return Task.CompletedTask; }
        public Task ClearAsync(CancellationToken ct) { Stored = null; return Task.CompletedTask; }
    }

    /// <summary>The test proxy: counts the token requests and can lose the response of one after the server handled it.</summary>
    private sealed class Proxy(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Tokens;
        public int DropTokenResponse;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath == "/connect/token" && ++Tokens == DropTokenResponse)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                response.Dispose();
                throw new HttpRequestException(HttpRequestError.ResponseEnded);
            }
            return response;
        }
    }

    private async Task<(OidcTestHost Host, AdjustableClock Clock)> StartAsync()
    {
        var database = $"clientsession_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var clock = new AdjustableClock();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string>
            {
                ["Identity:RateLimitPerMinute"] = "1000",
                ["Identity:DeviceRefreshReuseLeeway"] = "00:00:10",
            },
            clock: clock);
        await SeedUserAsync(host, "lucia", GlobalRole.User);
        return (host, clock);
    }

    private static DeviceCloudChannel Channel(Proxy proxy, ICredentialSink sink) =>
        new(new DeviceCloudClientOptions([Server], "devicecloud-agent-pc", "1.0.0", "linux", "x64", null), sink, null, null, proxy, null);

    private static async Task<string> LinkCodeAsync(OidcTestHost host)
    {
        var bearer = await LoginAsync(host, "lucia");
        var response = await SendAsync(host, HttpMethod.Post, "/api/devices/link-codes", null, bearer);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("code").GetString()!;
    }

    private static async Task<DeviceStatus> StatusAsync(OidcTestHost host, Guid id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IDeviceRepository>().GetAsync(new DeviceId(id), CancellationToken.None))!.Status;
    }

    private static async Task<HttpStatusCode> PrincipalAsync(OidcTestHost host, string token) =>
        (await host.GetPrincipalAsync(token, secure: true)).StatusCode;

    [Fact]
    public async Task The_client_links_with_a_code_and_refreshes_with_the_stored_credential()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var sink = new Sink();
        using var proxy = new Proxy(host.Factory.Server.CreateHandler());
        using var first = Channel(proxy, sink);

        var linked = await first.Session.LinkAsync(Server, await LinkCodeAsync(host), "Portátil", "windows", default);
        Assert.NotNull(sink.Stored);
        var r1 = sink.Stored.RefreshToken;

        Assert.Equal(linked.DeviceId, sink.Stored.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await PrincipalAsync(host, await first.Session.GetAccessTokenAsync(default)));

        using var restarted = Channel(proxy, sink); // a new process: only the stored credential
        var access = await restarted.Session.GetAccessTokenAsync(default);

        Assert.NotEqual(r1, sink.Stored.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, await PrincipalAsync(host, access));
        Assert.Equal(DeviceStatus.Active, await StatusAsync(host, linked.DeviceId));
    }

    // Escenario: refresco contra el servidor real con respuesta perdida
    [Fact]
    public async Task A_refresh_whose_response_is_lost_is_retried_and_the_Device_stays_active()
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var sink = new Sink();
        using var proxy = new Proxy(host.Factory.Server.CreateHandler());
        using var first = Channel(proxy, sink);
        var linked = await first.Session.LinkAsync(Server, await LinkCodeAsync(host), "Portátil", "linux", default);
        proxy.DropTokenResponse = 2;

        using var restarted = Channel(proxy, sink);
        var access = await restarted.Session.GetAccessTokenAsync(default);

        Assert.Equal(3, proxy.Tokens);
        Assert.Equal(HttpStatusCode.OK, await PrincipalAsync(host, access));
        Assert.Equal(DeviceStatus.Active, await StatusAsync(host, linked.DeviceId));
    }

    // Escenario: permiso denegado, credencial reutilizada
    [Fact]
    public async Task A_refresh_token_reused_outside_the_grace_requires_relinking()
    {
        var (host, clock) = await StartAsync();
        await using var _h = host;
        var sink = new Sink();
        using var proxy = new Proxy(host.Factory.Server.CreateHandler());
        using var first = Channel(proxy, sink);
        var linked = await first.Session.LinkAsync(Server, await LinkCodeAsync(host), "Portátil", "linux", default);
        var old = sink.Stored!;
        using var second = Channel(proxy, sink); // not disposed before the end: the proxy is shared
        await second.Session.GetAccessTokenAsync(default);
        clock.Advance(TimeSpan.FromSeconds(11));

        using var thief = Channel(proxy, new Sink { Stored = old });
        var error = await Assert.ThrowsAsync<ProtocolException>(() => thief.Session.GetAccessTokenAsync(default));
        var sent = proxy.Tokens;
        await Assert.ThrowsAsync<ProtocolException>(() => thief.Session.GetAccessTokenAsync(default));

        Assert.Equal("invalid_grant", error.Code);
        Assert.Equal(DeviceSessionState.RelinkRequired, thief.Session.State);
        Assert.Equal(sent, proxy.Tokens);
        Assert.Equal(DeviceStatus.RelinkRequired, await StatusAsync(host, linked.DeviceId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unlinking_ends_the_Session_on_the_server_and_clears_the_credential(bool revoke)
    {
        var (host, _) = await StartAsync();
        await using var _h = host;
        var sink = new Sink();
        using var proxy = new Proxy(host.Factory.Server.CreateHandler());
        using var channel = Channel(proxy, sink);
        var linked = await channel.Session.LinkAsync(Server, await LinkCodeAsync(host), "Portátil", "linux", default);
        var access = await channel.Session.GetAccessTokenAsync(default);

        await channel.Session.UnlinkAsync(revoke, default);

        Assert.Null(sink.Stored);
        Assert.Equal(DeviceSessionState.None, channel.Session.State);
        Assert.Equal(HttpStatusCode.Unauthorized, await PrincipalAsync(host, access));
        Assert.Equal(revoke ? DeviceStatus.Revoked : DeviceStatus.RelinkRequired, await StatusAsync(host, linked.DeviceId));
    }
}
