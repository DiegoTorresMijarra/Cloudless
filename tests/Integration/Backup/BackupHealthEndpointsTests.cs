using System.Net;
using System.Text.Json;
using DeviceCloud.Backup.Application.Ports;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0150 (backup.md 14.2), integration layer (ADR-0017): the Backup part of the health panel over PostgreSQL and HTTP.</summary>
public sealed class BackupHealthEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Endpoint = "/api/admin/health/backup";

    private sealed record Owner(Guid User, Guid Device, string Pwa, string DeviceToken, Guid Folder);

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required string ConnectionString { get; init; }
        public required string RootPwa { get; init; }
        public required string MartaPwa { get; init; }

        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        /// <summary>A user with a linked Device called <paramref name="deviceName"/>.</summary>
        public async Task<Owner> OwnerAsync(string user, string deviceName)
        {
            var userId = (await SeedUserAsync(Host, user, IdentityRole.User)).Value;
            await using var scope = Host.Factory.Services.CreateAsyncScope();
            var personal = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(userId, default))!;
            var device = Guid.NewGuid();
            var token = await Host.MintAsync("device", userId: userId, deviceId: device);
            Assert.Equal(1, await ScalarAsync($"WITH u AS (UPDATE identity.devices SET \"Name\" = '{deviceName}' WHERE \"Id\" = '{device}' RETURNING 1) SELECT count(*)::int FROM u"));
            return new Owner(userId, device, await LoginAsync(Host, user), token, personal.RootNodeId.Value);
        }

        public async Task<Guid> JobAsync(Owner owner, string name)
        {
            var created = await SendAsync(Host, HttpMethod.Post, "/api/backup/jobs", new
            {
                deviceId = owner.Device, name, targetFolderId = owner.Folder,
                sources = new[] { new { name, clientPath = $"/storage/emulated/0/{name}" } },
                schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
                deleteMode = "keep",
            }, owner.Pwa);
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            return (await JsonAsync(created)).GetProperty("id").GetGuid();
        }

        /// <summary>Fetches the Jobs as the Agent does (which records the Device's last contact, backup.md 6.2) and opens a Run of the Job.</summary>
        public async Task<Guid> RunAsync(Owner owner, Guid job)
        {
            var contact = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
            contact.Headers.Authorization = new("Bearer", owner.DeviceToken);
            contact.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
            var jobs = await Host.SecureClient().SendAsync(contact);
            Assert.True(jobs.StatusCode == HttpStatusCode.OK, await jobs.Content.ReadAsStringAsync());
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/backup/runs") { Content = System.Net.Http.Json.JsonContent.Create(new { jobId = job, trigger = "manual" }) };
            request.Headers.Authorization = new("Bearer", owner.DeviceToken);
            request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
            var open = await Host.SecureClient().SendAsync(request);
            Assert.True(open.StatusCode == HttpStatusCode.Created, await open.Content.ReadAsStringAsync());
            return (await JsonAsync(open)).GetProperty("id").GetGuid();
        }

        public async Task CancelAsync(Owner owner, Guid run)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/backup/runs/{run}/cancel") { Content = System.Net.Http.Json.JsonContent.Create(new { }) };
            request.Headers.Authorization = new("Bearer", owner.DeviceToken);
            request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
            var response = await Host.SecureClient().SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"health_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-health-it", Guid.NewGuid().ToString("N"));
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        await SeedUserAsync(host, "marta", IdentityRole.Admin);
        return new World
        {
            Host = host, ConnectionString = fixture.ConnectionStringFor(database),
            RootPwa = await LoginAsync(host, "root"), MartaPwa = await LoginAsync(host, "marta"),
        };
    }

    private static async Task<(JsonElement Body, string Text)> ReadAsync(World w, string query = "")
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint + query, null, w.RootPwa);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode} {text}");
        return (JsonDocument.Parse(text).RootElement, text);
    }

    private static string[] Names(JsonElement body) => [.. body.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("deviceName").GetString()!)];

    // Escenarios: el panel ordena primero lo atrasado, sin rutas; un trabajo de mantenimiento aparece con su ultima ejecucion;
    // include revoked
    [Fact]
    public async Task The_superadmin_sees_every_Device_with_the_overdue_ones_first_and_no_client_paths()
    {
        await using var w = await StartAsync();
        var pablo = await w.OwnerAsync("pablo", "Movil");
        var lucia = await w.OwnerAsync("lucia", "Portatil");
        var movilJob = await w.JobAsync(pablo, "DCIM");
        var portatilJob = await w.JobAsync(lucia, "Documentos");
        // Two Runs in the history of the Job: only the newest one is the last Run.
        await w.CancelAsync(pablo, await w.RunAsync(pablo, movilJob));
        var movilRun = await w.RunAsync(pablo, movilJob);
        var portatilRun = await w.RunAsync(lucia, portatilJob);
        await w.ScalarAsync($"UPDATE backup.backup_jobs SET \"OverdueSince\" = now() - interval '1 day' WHERE \"Id\" = '{portatilJob}'");
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IBackupMaintenanceRuns>();
            var at = DateTimeOffset.UtcNow.AddMinutes(1);
            var run = await runs.BeginAsync(BackupMaintenanceKind.AbandonRuns, at, default);
            await runs.EndAsync(run.Id, MaintenanceStatus.Succeeded, "{}", at.AddSeconds(2), default);
        }

        var (body, text) = await ReadAsync(w);

        Assert.Equal(["Portatil", "Movil"], Names(body));
        Assert.Equal(1, body.GetProperty("overdueJobs").GetInt32());
        var device = body.GetProperty("devices")[0];
        Assert.Equal(lucia.Device, device.GetProperty("deviceId").GetGuid());
        Assert.Equal("linux", device.GetProperty("platform").GetString());
        Assert.Equal("active", device.GetProperty("status").GetString());
        Assert.Equal(lucia.User, device.GetProperty("userId").GetGuid());
        Assert.Equal("lucia", device.GetProperty("userName").GetString());
        Assert.True(device.GetProperty("lastContactAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-10));
        var job = Assert.Single(device.GetProperty("jobs").EnumerateArray());
        Assert.Equal(portatilJob, job.GetProperty("jobId").GetGuid());
        Assert.Equal("Documentos", job.GetProperty("name").GetString());
        Assert.True(job.GetProperty("enabled").GetBoolean());
        Assert.Equal(portatilRun, job.GetProperty("lastRun").GetProperty("runId").GetGuid());
        Assert.False(string.IsNullOrEmpty(job.GetProperty("lastRun").GetProperty("state").GetString()));
        Assert.True(job.GetProperty("overdueSince").GetDateTimeOffset() < DateTimeOffset.UtcNow.AddHours(-23));
        var other = Assert.Single(body.GetProperty("devices")[1].GetProperty("jobs").EnumerateArray());
        Assert.Equal(movilRun, other.GetProperty("lastRun").GetProperty("runId").GetGuid());
        var abandon = Assert.Single(body.GetProperty("maintenance").EnumerateArray(), m => m.GetProperty("kind").GetString() == "abandon-runs");
        Assert.Equal("Succeeded", abandon.GetProperty("lastRun").GetProperty("status").GetString());
        Assert.False(abandon.GetProperty("running").GetBoolean());
        Assert.DoesNotContain("clientPath", text);
        Assert.DoesNotContain("/storage/emulated", text);

        await w.ScalarAsync($"UPDATE identity.devices SET \"RevokedAt\" = now() WHERE \"Id\" = '{pablo.Device}'");
        Assert.Equal(["Portatil"], Names((await ReadAsync(w)).Body));
        var withRevoked = (await ReadAsync(w, "?includeRevoked=true")).Body;
        Assert.Equal(["Portatil", "Movil"], Names(withRevoked));
        Assert.Equal("revoked", withRevoked.GetProperty("devices")[1].GetProperty("status").GetString());
    }

    // Escenario: un admin no lee los paneles
    [Fact]
    public async Task An_admin_gets_403_superadmin_required_and_the_denial_is_audited()
    {
        await using var w = await StartAsync();

        var response = await SendAsync(w.Host, HttpMethod.Get, Endpoint, null, w.MartaPwa);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{response.StatusCode} {text}");
        Assert.Equal("superadmin_required", JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        Assert.Equal(1L, await w.ScalarAsync("SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.access.denied' AND \"Outcome\" = 'Denied' AND \"Details\"->'data'->>'operation' = 'health.get' AND \"Details\"->'data'->>'reason' = 'superadmin_required'"));
    }
}
