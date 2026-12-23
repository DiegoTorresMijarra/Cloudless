using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0179 (backup.md 15.1), integration: the settings endpoints and the limit in <c>GET /api/backup/device/jobs</c>.</summary>
[Trait("Category", "Integration")]
public sealed class DeviceSettingsEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid DeviceId { get; init; }
        public required string Device { get; init; }

        public string Url => $"/api/backup/devices/{DeviceId}/settings";

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"devsettings_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Lucia = lucia, LuciaPwa = await LoginAsync(host, "lucia"), DeviceId = device,
            Device = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
    }

    private static async Task<HttpResponseMessage> PutAsync(World w, string bearer, long? limit, string? ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, w.Url)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { uploadBandwidthLimitBytesPerSecond = limit }),
        };
        request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<(long? Limit, int Version)> ReadAsync(World w, string bearer)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, w.Url, null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var limit = body.GetProperty("uploadBandwidthLimitBytesPerSecond");
        return (limit.ValueKind == JsonValueKind.Null ? null : limit.GetInt64(), body.GetProperty("version").GetInt32());
    }

    private static async Task<HttpResponseMessage> JobsAsync(World w, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
        request.Headers.Authorization = new("Bearer", w.Device);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static async Task<List<(string Action, string Outcome, JsonElement Details)>> AuditAsync(World w)
    {
        await using var scope = w.Host.Factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Entries.AsNoTracking()
            .Where(e => e.Action.StartsWith("backup.")).OrderBy(e => e.At).ToListAsync();
        return entries.Select(e =>
        {
            var details = JsonDocument.Parse(e.DetailsJson).RootElement;
            return (e.Action, details.GetProperty("outcome").GetString()!, details);
        }).ToList();
    }

    // Escenario: el propietario fija el límite y el agente lo recibe
    [Fact]
    public async Task The_owner_sets_the_limit_and_the_agent_receives_it_with_a_new_ETag()
    {
        await using var w = await StartAsync();
        var first = await JobsAsync(w);
        var etag = first.Headers.ETag!.Tag;
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(first)).GetProperty("device").GetProperty("uploadBandwidthLimitBytesPerSecond").ValueKind);
        Assert.Equal(HttpStatusCode.NotModified, (await JobsAsync(w, etag)).StatusCode);

        var put = await PutAsync(w, w.LuciaPwa, 2_097_152, "\"0\"");

        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal((2_097_152L, 1), await ReadAsync(w, w.LuciaPwa));
        var changed = await JobsAsync(w, etag);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag!.Tag);
        Assert.Equal(2_097_152, (await JsonAsync(changed)).GetProperty("device").GetProperty("uploadBandwidthLimitBytesPerSecond").GetInt64());
        Assert.Equal(HttpStatusCode.NotModified, (await JobsAsync(w, changed.Headers.ETag!.Tag)).StatusCode);

        var updated = Assert.Single(await AuditAsync(w), e => e.Action == BackupAuditActions.DeviceSettingsUpdated);
        Assert.Equal("Succeeded", updated.Outcome);
        Assert.Equal("null", updated.Details.GetProperty("data").GetProperty("old").GetString());
        Assert.Equal("2097152", updated.Details.GetProperty("data").GetProperty("new").GetString());

        // Escenario: quitar el límite
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(w, w.LuciaPwa, null, "\"1\"")).StatusCode);
        var removed = await JobsAsync(w, changed.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(removed)).GetProperty("device").GetProperty("uploadBandwidthLimitBytesPerSecond").ValueKind);
    }

    // Escenarios: valor fuera de rango y revisión antigua
    [Fact]
    public async Task Invalid_values_and_stale_or_missing_revisions_are_rejected_with_their_codes()
    {
        await using var w = await StartAsync();

        await AssertErrorAsync(await PutAsync(w, w.LuciaPwa, 1000, "\"0\""), HttpStatusCode.BadRequest, "invalid_bandwidth_limit");
        Assert.Equal(((long?)null, 0), await ReadAsync(w, w.LuciaPwa));
        await AssertErrorAsync(await PutAsync(w, w.LuciaPwa, 2_097_152, null), (HttpStatusCode)428, "revision_required");

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(w, w.LuciaPwa, 2_097_152, "\"0\"")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(w, w.LuciaPwa, 4_194_304, "\"1\"")).StatusCode);
        await AssertErrorAsync(await PutAsync(w, w.LuciaPwa, 8_388_608, "\"1\""), HttpStatusCode.PreconditionFailed, "revision_mismatch");
        Assert.Equal((4_194_304L, 2), await ReadAsync(w, w.LuciaPwa));
    }

    // Escenarios: un admin lee pero no cambia; acceso ajeno
    [Fact]
    public async Task An_admin_reads_and_cannot_change_and_others_see_nothing()
    {
        await using var w = await StartAsync();
        var ana = await SeedUserAsync(w.Host, "ana", IdentityRole.Admin);
        await AssignAsync(w.Host, ana, new(w.Lucia));
        var anaPwa = await LoginAsync(w.Host, "ana");
        await SeedUserAsync(w.Host, "pedro", IdentityRole.User);
        var pedro = await LoginAsync(w.Host, "pedro");

        Assert.Equal(((long?)null, 0), await ReadAsync(w, anaPwa));
        await AssertErrorAsync(await PutAsync(w, anaPwa, 2_097_152, "\"0\""), HttpStatusCode.Forbidden, "device_settings_not_manageable");
        await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Get, w.Url, null, pedro), HttpStatusCode.NotFound, "device_not_found");
        await AssertErrorAsync(await PutAsync(w, w.Device, 2_097_152, "\"0\""), HttpStatusCode.Forbidden, "session_kind_not_allowed");
        Assert.Equal(((long?)null, 0), await ReadAsync(w, w.LuciaPwa));

        var denied = (await AuditAsync(w)).Where(e => e.Action == BackupAuditActions.AccessDenied).ToList();
        Assert.All(denied, e => Assert.Equal("Denied", e.Outcome));
        Assert.Contains(denied, e => e.Details.GetProperty("data").GetProperty("reason").GetString() == "device_settings_not_manageable");
    }

    // Escenario: Dispositivo revocado
    [Fact]
    public async Task A_revoked_Device_cannot_be_changed()
    {
        await using var w = await StartAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.DeviceId}/revoke", null, w.LuciaPwa)).StatusCode);

        await AssertErrorAsync(await PutAsync(w, w.LuciaPwa, 2_097_152, "\"0\""), HttpStatusCode.Conflict, "device_not_active");
    }
}
