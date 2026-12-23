using System.Net;
using System.Security.Cryptography;
using System.Text;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0122 (backup.md 6.11, 6.12), integration layer (ADR-0017): cutting the Runs of revoked, relink_required or deactivated owners over PostgreSQL.</summary>
public sealed class DeviceCutTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class NoPublisher : IIdentityEventPublisher
    {
        public Task PublishAsync(IIdentityEvent @event, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required string RootPwa { get; init; }
        public required Guid Target { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public Guid Job { get; set; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(bool publishEvents = true)
    {
        var database = $"devicecut_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-devicecut-it", Guid.NewGuid().ToString("N"));
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging }, configureServices: s =>
            {
                if (publishEvents) return;
                s.RemoveAll<IIdentityEventPublisher>();
                s.AddScoped<IIdentityEventPublisher, NoPublisher>();
            });
        await SeedUserAsync(host, "root", IdentityRole.Superadmin);
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        await SeedUserAsync(host, "pablo", IdentityRole.User);
        var luciaPwa = await LoginAsync(host, "lucia");
        var rootPwa = await LoginAsync(host, "root");
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World { Host = host, Lucia = lucia, LuciaPwa = luciaPwa, RootPwa = rootPwa, Target = target, Device = device, DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device) };
        (w.Job, w.Run) = await OpenRunAsync(w, device, w.DeviceToken, "Fotos");
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<(Guid Job, Guid Run)> OpenRunAsync(World w, Guid device, string token, string name)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = device, name, targetFolderId = w.Target,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        return (jobId, await OpenOnJobAsync(w, jobId, token));
    }

    private static async Task<Guid> OpenOnJobAsync(World w, Guid jobId, string token)
    {
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId, trigger = "manual" }, token);
        var body = await JsonAsync(open);
        Assert.True(open.StatusCode == HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static async Task PlanAsync(World w, params string[] contents)
    {
        var entries = contents.Select((c, i) => new { source = "DCIM", path = $"f{i}.jpg", size = Encoding.UTF8.GetByteCount(c), mtime = Mtime(), sha256 = "sha256:" + Hex(c) }).ToArray();
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = entries.Length, deletionCount = 0 });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
    }

    private static async Task UploadAsync(World w, string uploadId, string path, string content)
    {
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var client = new TusTestClient(http);
        var size = Encoding.UTF8.GetByteCount(content);
        var metadata = new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = w.Run.ToString(), ["nodePath"] = $"DCIM/{path}",
            ["sha256"] = "sha256:" + Hex(content), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        };
        using var created = await client.CreateAsync("/uploads", size, metadata);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = new Uri(http.BaseAddress!, created.Headers.Location!);
        using var patch = await client.PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes(content)), size);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());
    }

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();
    private static Task<string?> StateAsync(World w, Guid run) => TextAsync(w, $"SELECT \"State\" FROM backup.backup_runs WHERE \"Id\" = '{run}'");
    private static Task<string?> ReasonAsync(World w, Guid run) => TextAsync(w, $"SELECT \"EndReason\" FROM backup.backup_runs WHERE \"Id\" = '{run}'");
    private static Task<string?> ReservationAsync(World w) => TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" DESC LIMIT 1");
    private static Task<string?> UploadStatesAsync(World w) => TextAsync(w, "SELECT string_agg(\"State\", ',' ORDER BY \"State\") FROM ingest.uploads");
    private static Task<long> RunEventsAsync(World w) => CountAsync(w, "SELECT count(*) FROM audit.audit_entries WHERE \"Action\" = 'backup.run.finished'");
    private static async Task<long> CountAsync(World w, string sql) => Convert.ToInt64(await RawAsync(w, sql));

    private static async Task ExecAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync();
    }

    private static Task<ReconcileDevicesResult> ReconcileAsync(World w) => InScopeAsync(w.Host, sp => sp.GetRequiredService<ReconcileDevices>().ExecuteAsync(default));

    // Escenario: dispositivo revocado
    [Fact]
    public async Task Revoking_a_Device_cancels_its_Run_cancels_the_uploads_and_releases_the_reservation()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");

        var revoke = await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Device}/revoke", null, w.LuciaPwa);

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal("Cancelled", await StateAsync(w, w.Run));
        Assert.Equal("device_revoked", await ReasonAsync(w, w.Run));
        Assert.Equal("Cancelled", await UploadStatesAsync(w));
        Assert.Equal("Released", await ReservationAsync(w));
        Assert.Equal(1, await RunEventsAsync(w));
    }

    // Issue 0182, escenario: desvincular revocando desde el propio agente
    [Fact]
    public async Task Unlinking_with_revoke_from_the_agent_cancels_its_Run_with_device_revoked()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");

        var unlink = await DeviceAsync(w, HttpMethod.Post, "/api/devices/me/unlink", new { revoke = true });

        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Equal("Cancelled", await StateAsync(w, w.Run));
        Assert.Equal("device_revoked", await ReasonAsync(w, w.Run));
        Assert.Equal("Cancelled", await UploadStatesAsync(w));
        Assert.Equal("Released", await ReservationAsync(w));
    }

    // Escenario: la siguiente peticion del dispositivo revocado es 401
    [Fact]
    public async Task The_next_request_of_a_revoked_Device_is_401()
    {
        await using var w = await StartAsync();
        await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Device}/revoke", null, w.LuciaPwa);

        var next = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 0, entryCount = 0, deletionCount = 0 });

        Assert.Equal(HttpStatusCode.Unauthorized, next.StatusCode);
    }

    // Escenario: relink_required y ReconcileDevices
    [Fact]
    public async Task A_Device_in_relink_required_has_its_Run_failed_by_ReconcileDevices()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await ExecAsync(w, $"UPDATE identity.devices SET \"CredentialId\" = NULL WHERE \"Id\" = '{w.Device}'");

        var result = await ReconcileAsync(w);

        Assert.Equal(1, result.Cut);
        Assert.Equal("Failed", await StateAsync(w, w.Run));
        Assert.Equal("device_relink_required", await ReasonAsync(w, w.Run));
        Assert.Equal("Released", await ReservationAsync(w));
        Assert.Equal("Cancelled", await UploadStatesAsync(w));
    }

    // Escenario: relink rapido
    [Fact]
    public async Task A_quick_relink_opens_a_new_Run_and_the_previous_one_ends_device_relink_required()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, "AAAA");
        await ExecAsync(w, $"UPDATE identity.devices SET \"RelinkedAt\" = now() WHERE \"Id\" = '{w.Device}'");

        var newRun = await OpenOnJobAsync(w, w.Job, w.DeviceToken);

        Assert.NotEqual(w.Run, newRun);
        Assert.Equal("Failed", await StateAsync(w, w.Run));
        Assert.Equal("device_relink_required", await ReasonAsync(w, w.Run));
        Assert.Equal("Planning", await StateAsync(w, newRun));
        Assert.Equal("Released", await TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" ASC LIMIT 1"));
    }

    [Fact]
    public async Task ReconcileDevices_before_the_new_Run_fails_the_previous_one_the_same_way()
    {
        await using var w = await StartAsync();
        await ExecAsync(w, $"UPDATE identity.devices SET \"RelinkedAt\" = now() WHERE \"Id\" = '{w.Device}'");

        await ReconcileAsync(w);

        Assert.Equal("Failed", await StateAsync(w, w.Run));
        Assert.Equal("device_relink_required", await ReasonAsync(w, w.Run));
        Assert.Equal(1, await RunEventsAsync(w));
    }

    // Escenario: usuario desactivado
    [Fact]
    public async Task Deactivating_the_user_cancels_the_Runs_of_every_Device()
    {
        await using var w = await StartAsync();
        var pc = Guid.NewGuid();
        var pcToken = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: pc);
        var (_, pcRun) = await OpenRunAsync(w, pc, pcToken, "Documentos");

        var deactivate = await SendAsync(w.Host, HttpMethod.Post, $"/api/admin/users/{w.Lucia}/deactivate", null, w.RootPwa);

        Assert.Equal(HttpStatusCode.NoContent, deactivate.StatusCode);
        Assert.Equal(("Cancelled", "user_deactivated"), (await StateAsync(w, w.Run), await ReasonAsync(w, w.Run)));
        Assert.Equal(("Cancelled", "user_deactivated"), (await StateAsync(w, pcRun), await ReasonAsync(w, pcRun)));
    }

    // Escenario: evento perdido
    [Fact]
    public async Task A_lost_DeviceRevoked_event_is_repaired_by_ReconcileDevices()
    {
        await using var w = await StartAsync(publishEvents: false);
        var revoke = await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Device}/revoke", null, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.NotEqual("Cancelled", await StateAsync(w, w.Run));

        await ReconcileAsync(w);

        Assert.Equal("Cancelled", await StateAsync(w, w.Run));
        Assert.Equal("device_revoked", await ReasonAsync(w, w.Run));
    }

    // Escenario: las versiones ya creadas se conservan
    [Fact]
    public async Task Versions_already_created_are_kept_when_the_Device_is_revoked()
    {
        await using var w = await StartAsync();
        var contents = new[] { "AAAA", "BBBB", "CCCC" };
        await PlanAsync(w, contents);
        var uploads = (await TextAsync(w, $"SELECT string_agg(\"UploadId\"::text, ',' ORDER BY \"Seq\") FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}'"))!.Split(',');
        for (var i = 0; i < uploads.Length; i++) await UploadAsync(w, uploads[i], $"f{i}.jpg", contents[i]);
        var before = await CountAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Committed'");
        Assert.Equal(3, before);

        await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Device}/revoke", null, w.LuciaPwa);

        Assert.Equal("Cancelled", await StateAsync(w, w.Run));
        Assert.Equal(3, await CountAsync(w, "SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Committed'"));
        Assert.Equal(3, await CountAsync(w, "SELECT count(*) FROM storage.file_versions"));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task Another_user_cannot_revoke_the_Device_and_the_Run_stays_active()
    {
        await using var w = await StartAsync();
        var pablo = await LoginAsync(w.Host, "pablo");

        var response = await SendAsync(w.Host, HttpMethod.Post, $"/api/devices/{w.Device}/revoke", null, pablo);
        var body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("device_not_found", body.GetProperty("code").GetString());
        Assert.Equal("Planning", await StateAsync(w, w.Run));
    }

    // Planificador: el pase queda registrado y es idempotente
    [Fact]
    public async Task A_scheduled_pass_is_recorded_with_its_stats_and_a_second_pass_cuts_nothing()
    {
        await using var w = await StartAsync();
        await ExecAsync(w, $"UPDATE identity.devices SET \"RevokedAt\" = now(), \"RevokedByUserId\" = \"UserId\" WHERE \"Id\" = '{w.Device}'");

        var first = await InScopeAsync(w.Host, sp => sp.GetRequiredService<DeviceCloud.Backup.Application.Jobs.ReconcileDevicesPass>().RunAsync(default));
        var second = await InScopeAsync(w.Host, sp => sp.GetRequiredService<DeviceCloud.Backup.Application.Jobs.ReconcileDevicesPass>().RunAsync(default));

        Assert.Equal(DeviceCloud.Backup.Application.Jobs.MaintenanceOutcome.Succeeded, first);
        Assert.Equal(DeviceCloud.Backup.Application.Jobs.MaintenanceOutcome.Succeeded, second);
        Assert.Equal("device_revoked", await ReasonAsync(w, w.Run));
        Assert.Equal("1,0", await TextAsync(w, "SELECT string_agg(\"Stats\"::jsonb ->> 'cut', ',' ORDER BY \"StartedAt\") FROM backup.backup_maintenance_runs WHERE \"Status\" = 'Succeeded'"));
        Assert.Equal(1, await RunEventsAsync(w));
    }
}
