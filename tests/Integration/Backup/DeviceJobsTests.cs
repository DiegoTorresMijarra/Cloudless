using System.Net;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0110 (backup.md 6.2, protocolo-backup.md 4.2), integration layer (ADR-0017): two real Device Sessions and a Pwa Session over PostgreSQL.</summary>
public sealed class DeviceJobsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid PhoneId { get; init; }
        public required string Phone { get; init; }
        public required Guid TabletId { get; init; }
        public required string Tablet { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"devjobs_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var phone = Guid.NewGuid();
        var tablet = Guid.NewGuid();
        return new World
        {
            Host = host, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"),
            PhoneId = phone, Phone = await host.MintAsync("device", userId: lucia, deviceId: phone),
            TabletId = tablet, Tablet = await host.MintAsync("device", userId: lucia, deviceId: tablet),
        };
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static async Task<Guid> CreateJobAsync(World w, Guid device, string name)
    {
        var body = new
        {
            deviceId = device, name, targetFolderId = w.LuciaRoot,
            sources = new[] { new { name, clientPath = "/storage/emulated/0/" + name } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        };
        var response = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", body, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<HttpResponseMessage> JobsAsync(World w, string bearer, string? version = "1", string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
        request.Headers.Authorization = new("Bearer", bearer);
        if (version is not null) request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, version);
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    // Escenario: el agente lee sus Jobs
    [Fact]
    public async Task The_Device_reads_its_Jobs_without_the_disabled_and_deleted_ones_missing_and_touches_the_contact()
    {
        await using var w = await StartAsync();
        var fotos = await CreateJobAsync(w, w.PhoneId, "Fotos");
        var docs = await CreateJobAsync(w, w.PhoneId, "Docs");
        var gone = await CreateJobAsync(w, w.PhoneId, "Viejo");
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{docs}/disable", null, w.LuciaPwa)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/backup/jobs/{gone}", null, w.LuciaPwa)).StatusCode);

        var response = await JobsAsync(w, w.Phone);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(response.Headers.ETag?.Tag));
        var body = await JsonAsync(response);
        Assert.Equal(w.PhoneId, body.GetProperty("deviceId").GetGuid());
        Assert.True(body.TryGetProperty("serverTime", out _));
        var jobs = body.GetProperty("jobs").EnumerateArray().ToList();
        Assert.Equal(2, jobs.Count);
        var photos = jobs.Single(j => j.GetProperty("id").GetGuid() == fotos);
        Assert.True(photos.GetProperty("enabled").GetBoolean());
        Assert.False(photos.GetProperty("runRequested").GetBoolean());
        Assert.Equal("keep", photos.GetProperty("deleteMode").GetString());
        Assert.Equal("interval", photos.GetProperty("schedule").GetProperty("kind").GetString());
        Assert.Equal("/storage/emulated/0/Fotos", photos.GetProperty("sources")[0].GetProperty("clientPath").GetString());
        Assert.Equal(JsonValueKind.Null, photos.GetProperty("filters").ValueKind);
        Assert.False(jobs.Single(j => j.GetProperty("id").GetGuid() == docs).GetProperty("enabled").GetBoolean());
        Assert.DoesNotContain(jobs, j => j.GetProperty("id").GetGuid() == gone);

        var state = await InScopeAsync(w.Host, sp => sp.GetRequiredService<IDeviceBackupStateStore>().GetAsync(new DeviceId(w.PhoneId), default));
        Assert.NotNull(state);
        Assert.Equal(1, state!.LastProtocolVersion);
        Assert.True(DateTimeOffset.UtcNow - state.LastContactAt < TimeSpan.FromMinutes(2));
    }

    // Escenario: sin cambios responde 304
    [Fact]
    public async Task A_matching_ETag_answers_304_without_a_body()
    {
        await using var w = await StartAsync();
        await CreateJobAsync(w, w.PhoneId, "Fotos");
        var etag = (await JobsAsync(w, w.Phone)).Headers.ETag!.Tag;

        var response = await JobsAsync(w, w.Phone, ifNoneMatch: etag);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal(etag, response.Headers.ETag?.Tag);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
    }

    // Escenario: pedir ahora marca runRequested
    [Fact]
    public async Task Run_now_shows_as_runRequested_and_changes_the_ETag()
    {
        await using var w = await StartAsync();
        var id = await CreateJobAsync(w, w.PhoneId, "Fotos");
        var etag = (await JobsAsync(w, w.Phone)).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{id}/run-now", null, w.LuciaPwa)).StatusCode);

        var response = await JobsAsync(w, w.Phone, ifNoneMatch: etag);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual(etag, response.Headers.ETag!.Tag);
        Assert.True((await JsonAsync(response)).GetProperty("jobs")[0].GetProperty("runRequested").GetBoolean());
    }

    // Escenario: crear un Job cambia el ETag; borrarlo también
    [Fact]
    public async Task Creating_and_deleting_a_Job_invalidate_the_old_ETag()
    {
        await using var w = await StartAsync();
        var first = await CreateJobAsync(w, w.PhoneId, "Fotos");
        var etag = (await JobsAsync(w, w.Phone)).Headers.ETag!.Tag;

        await CreateJobAsync(w, w.PhoneId, "Docs");
        var afterCreate = await JobsAsync(w, w.Phone, ifNoneMatch: etag);
        Assert.Equal(HttpStatusCode.OK, afterCreate.StatusCode);
        Assert.Equal(2, (await JsonAsync(afterCreate)).GetProperty("jobs").GetArrayLength());

        var current = afterCreate.Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/backup/jobs/{first}", null, w.LuciaPwa)).StatusCode);
        var afterDelete = await JobsAsync(w, w.Phone, ifNoneMatch: current);
        Assert.Equal(HttpStatusCode.OK, afterDelete.StatusCode);
        Assert.Equal(1, (await JsonAsync(afterDelete)).GetProperty("jobs").GetArrayLength());
    }

    // Escenario: sin cabecera de versión
    [Fact]
    public async Task Without_the_protocol_header_the_answer_is_426()
    {
        await using var w = await StartAsync();
        var response = await JobsAsync(w, w.Phone, version: null);

        Assert.Equal((HttpStatusCode)426, response.StatusCode);
        Assert.Equal("protocol_unsupported", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    // Escenario: aislamiento entre Dispositivos
    [Fact]
    public async Task A_Device_never_sees_the_Jobs_of_another_Device()
    {
        await using var w = await StartAsync();
        await CreateJobAsync(w, w.PhoneId, "Fotos");
        var tabletJob = await CreateJobAsync(w, w.TabletId, "Tablet");

        var phone = await JsonAsync(await JobsAsync(w, w.Phone));
        var tablet = await JsonAsync(await JobsAsync(w, w.Tablet));

        Assert.Equal("Fotos", Assert.Single(phone.GetProperty("jobs").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(tabletJob, Assert.Single(tablet.GetProperty("jobs").EnumerateArray()).GetProperty("id").GetGuid());
    }

    // Escenario: permiso denegado a una sesión que no es de Dispositivo
    [Fact]
    public async Task A_Pwa_Session_is_403_device_session_required_and_audited()
    {
        await using var w = await StartAsync();
        var response = await JobsAsync(w, w.LuciaPwa);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("device_session_required", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Contains(await AuditAsync(w.Host), a => a.Action == "backup.access.denied" && a.Outcome == "Denied");
    }

    [Fact]
    public async Task A_revoked_Device_loses_its_Session_before_reaching_the_use_case_401()
    {
        await using var w = await StartAsync();
        await using (var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]))
        {
            await connection.OpenAsync();
            await using var revoke = new NpgsqlCommand("UPDATE identity.devices SET \"RevokedAt\" = now(), \"RevokedByUserId\" = \"UserId\" WHERE \"Id\" = @d", connection);
            revoke.Parameters.AddWithValue("d", w.PhoneId);
            Assert.Equal(1, await revoke.ExecuteNonQueryAsync());
        }

        var response = await JobsAsync(w, w.Phone);

        // Identity rejects the Session of a revoked Device first; device_not_active is the use case's second line (covered in unit tests).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
