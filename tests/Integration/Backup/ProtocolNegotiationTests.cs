using System.Net;
using System.Text.Json;
using DeviceCloud.Api.Security;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0108: version negotiation (<c>GET /api/backup/protocol</c>), the version filter on the Device paths and the
/// <c>DeviceSession</c> policy, with the real Host and PostgreSQL.
/// </summary>
public sealed class ProtocolNegotiationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    /// <summary>Test endpoints on the paths the filter covers (production endpoints arrive with 0110 onwards).</summary>
    private sealed class ProtocolHarness : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(e =>
            {
                e.MapGet("/api/backup/device/test", () => Results.Ok(new { ok = true })).RequireCurrentPrincipal();
                e.MapGet("/api/backup/runs/test", () => Results.Ok(new { ok = true })).RequireCurrentPrincipal();
                e.MapGet("/api/uploads/{id}/probe", (string id) => Results.Ok(new { id })).RequireCurrentPrincipal();
            });
        };
    }

    private async Task<OidcTestHost> StartAsync()
    {
        var database = $"protocol_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        return await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: s => s.AddTransient<IStartupFilter, ProtocolHarness>());
    }

    private static async Task<HttpResponseMessage> GetAsync(OidcTestHost host, string path, string? bearer, string? version = null, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (version is not null) request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, version);
        return await host.SecureClient().SendAsync(request);
    }

    private static async Task<string> DeviceBearerAsync(OidcTestHost host)
    {
        var owner = await SeedUserAsync(host, "lucia", IdentityRole.User);
        return await host.MintAsync("device", userId: owner.Value, deviceId: Guid.NewGuid());
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        return (await audit.Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync())
            .Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    // Escenario: negociar la versión
    [Fact]
    public async Task A_Device_negotiates_the_version_without_the_header()
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/protocol", await DeviceBearerAsync(host));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(1, body.GetProperty("current").GetInt32());
        Assert.Equal(1, body.GetProperty("minimum").GetInt32());
        Assert.Equal(1, body.GetProperty("supported")[0].GetInt32());
        var limits = body.GetProperty("limits");
        Assert.Equal(1000, limits.GetProperty("batchMaxEntries").GetInt32());
        Assert.Equal(1048576, limits.GetProperty("batchMaxBytes").GetInt32());
        Assert.Equal(200000, limits.GetProperty("planMaxEntries").GetInt32());
        Assert.Equal(1024, limits.GetProperty("pathMaxChars").GetInt32());
        Assert.Equal(64, limits.GetProperty("pathMaxSegments").GetInt32());
        Assert.Equal(10737418240, limits.GetProperty("maxFileBytes").GetInt64());
        Assert.Equal(67108864, limits.GetProperty("maxPatchBytes").GetInt64());
        Assert.Equal(4, limits.GetProperty("maxConcurrentUploads").GetInt32());
        Assert.Equal(60, limits.GetProperty("requestsPerMinute").GetInt32());
        Assert.Equal(600, limits.GetProperty("tusRequestsPerMinute").GetInt32());
        Assert.Equal(360, limits.GetProperty("runInactivityMinutes").GetInt32());
        Assert.Equal(7, limits.GetProperty("maxRunDays").GetInt32());
    }

    // Escenario: error, versión no admitida
    [Theory]
    [InlineData("/api/backup/device/test")]
    [InlineData("/api/backup/runs/test")]
    [InlineData("/api/uploads/abc/probe")]
    public async Task An_unsupported_version_on_a_Device_path_is_426_with_the_range(string path)
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, path, await DeviceBearerAsync(host), version: "7");

        Assert.Equal((HttpStatusCode)426, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("protocol_unsupported", body.GetProperty("code").GetString());
        Assert.Equal(1, body.GetProperty("minimum").GetInt32());
        Assert.Equal(1, body.GetProperty("current").GetInt32());
        Assert.Equal("1", response.Headers.GetValues(ProtocolHeaders.ProtocolMin).Single());
        Assert.Equal("1", response.Headers.GetValues(ProtocolHeaders.ProtocolMax).Single());
        Assert.Contains("DeviceCloud-Protocol/1", response.Headers.GetValues("Upgrade").Single());
    }

    [Fact]
    public async Task A_supported_version_passes_the_filter()
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/device/test", await DeviceBearerAsync(host), version: "1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task A_malformed_version_is_426(string version)
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/device/test", await DeviceBearerAsync(host), version);
        Assert.Equal((HttpStatusCode)426, response.StatusCode);
    }

    // Escenario: error, sin cabecera de versión
    [Fact]
    public async Task A_Device_without_the_header_gets_426()
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/device/test", await DeviceBearerAsync(host));

        Assert.Equal((HttpStatusCode)426, response.StatusCode);
        Assert.Equal("protocol_unsupported", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_filter_runs_after_authentication_so_an_anonymous_request_is_401_not_426()
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/device/test", bearer: null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OPTIONS_is_not_filtered()
    {
        await using var host = await StartAsync();
        var response = await GetAsync(host, "/api/backup/device/test", await DeviceBearerAsync(host), method: HttpMethod.Options);
        Assert.NotEqual((HttpStatusCode)426, response.StatusCode);
    }

    // Escenario: una Sesión Pwa no necesita la cabecera de versión
    [Theory]
    [InlineData("GET", "/api/uploads/abc/probe")]
    [InlineData("GET", "/api/backup/device/test")]
    public async Task A_Pwa_Session_is_never_filtered(string method, string path)
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", IdentityRole.User);
        var response = await GetAsync(host, path, await LoginAsync(host, "lucia"), method: new HttpMethod(method));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Escenario: una Sesión Pwa no necesita la cabecera de versión (el endpoint tus real, 0115, la rechaza por no ser de Dispositivo, no por la versión)
    [Fact]
    public async Task A_Pwa_Session_on_the_tus_endpoint_is_not_filtered_by_version_but_refused_as_not_a_Device()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", IdentityRole.User);
        var response = await GetAsync(host, "/uploads", await LoginAsync(host, "lucia"), method: HttpMethod.Post);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Escenario: permiso denegado a una sesión que no es de Dispositivo
    [Fact]
    public async Task A_Pwa_Session_on_the_protocol_endpoint_is_403_device_session_required_and_audited()
    {
        await using var host = await StartAsync();
        await SeedUserAsync(host, "lucia", IdentityRole.User);
        var response = await GetAsync(host, "/api/backup/protocol", await LoginAsync(host, "lucia"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("device_session_required", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Contains(await AuditAsync(host), a => a.Action == "backup.access.denied" && a.Outcome == "Denied");
    }

    [Fact]
    public async Task The_protocol_endpoint_without_a_session_is_401()
    {
        await using var host = await StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(host, "/api/backup/protocol", bearer: null)).StatusCode);
    }
}
