using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Ingest.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0119 (backup.md 6.9, protocolo-backup.md 4.11), integration layer (ADR-0017): completing the Run over PostgreSQL, real Ingest and the real tus endpoint.</summary>
public sealed class CompleteRunTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Content = "ORIGINAL-CONTENT";

    /// <summary>Lets a test drop the <c>UploadCommitted</c> event before it reaches Backup (a lost event).</summary>
    private sealed class MuteSwitch { public volatile bool Muted; }

    private sealed class MutableCommittedHandler(MuteSwitch mute, UploadResultHandlers inner) : IIngestEventHandler<UploadCommitted>
    {
        public Task HandleAsync(UploadCommitted @event, CancellationToken ct) => mute.Muted ? Task.CompletedTask : inner.HandleAsync(@event, ct);
    }

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required MuteSwitch Mute { get; init; }
        public Guid Run { get; set; }
        public Guid Entry { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = $"complete_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-complete-it", Guid.NewGuid().ToString("N"));
        var mute = new MuteSwitch();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging }, configureServices: s =>
            {
                s.RemoveAll<IIngestEventHandler<UploadCommitted>>();
                s.AddScoped<IIngestEventHandler<UploadCommitted>>(sp => new MutableCommittedHandler(mute, sp.GetRequiredService<UploadResultHandlers>()));
            });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var luciaPwa = await LoginAsync(host, "lucia");
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World { Host = host, Lucia = lucia, LuciaPwa = luciaPwa, Device = device, Mute = mute, DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device) };
        w.Run = await OpenRunAsync(w, target);
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static HttpRequestMessage DeviceRequest(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return request;
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null) =>
        w.Host.SecureClient().SendAsync(DeviceRequest(w, method, path, body, bearer));

    private static async Task<Guid> OpenRunAsync(World w, Guid target)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = w.Device, name = "Fotos", targetFolderId = target,
            sources = new[] { new { name = "DCIM", clientPath = "/storage/emulated/0/DCIM" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        }, w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    /// <summary>Plans one upload of <see cref="Content"/> and closes the plan: the Run is left in Uploading with the entry Planned and its upload Ready.</summary>
    private static async Task PlanOneUploadAsync(World w)
    {
        var entry = new { source = "DCIM", path = "a.jpg", size = Encoding.UTF8.GetByteCount(Content), mtime = Mtime(), sha256 = "sha256:" + Hex(Content) };
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries = new[] { entry }, deletions = Array.Empty<object>() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 1, deletionCount = 0 });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        w.Entry = (Guid)(await RawAsync(w, $"SELECT \"EntryId\" FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}'"))!;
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
    private static Task<string?> EntryColumnAsync(World w, string column) => TextAsync(w, $"SELECT \"{column}\"::text FROM backup.backup_run_entries WHERE \"EntryId\" = '{w.Entry}'");
    private static Task<string?> StatAsync(World w, string name) => TextAsync(w, $"SELECT (\"Stats\"::jsonb ->> '{name}') FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'");

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        var entries = await InScopeAsync(host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync());
        return entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("outcome").GetString()!)).ToList();
    }

    /// <summary>Uploads bytes that do not match the declared hash (same size) through the real tus endpoint and returns the response (a 460).</summary>
    private static async Task<HttpResponseMessage> UploadWrongBytesAsync(World w, string uploadId, string declaredContent)
    {
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var client = new TusTestClient(http);
        var size = Encoding.UTF8.GetByteCount(declaredContent);
        var metadata = new Dictionary<string, string>
        {
            ["uploadId"] = uploadId,
            ["runId"] = w.Run.ToString(),
            ["nodePath"] = "DCIM/a.jpg",
            ["sha256"] = "sha256:" + Hex(declaredContent),
            ["size"] = size.ToString(),
            ["mtime"] = Mtime().Replace("Z", ".000Z"),
        };
        using var created = await client.CreateAsync("/uploads", size, metadata);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = new Uri(http.BaseAddress!, created.Headers.Location!);
        var wrong = new string('Z', size);
        return await client.PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes(wrong)), size);
    }

    private static async Task<string> CurrentUploadIdAsync(World w) => (await EntryColumnAsync(w, "UploadId"))!;

    private static Task<HttpResponseMessage> ReplanAsync(World w, string content, Guid? entry = null, string? bearer = null) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/replans",
            new { entryId = entry ?? w.Entry, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) }, bearer);

    /// <summary>Uploads <paramref name="sent"/> (declaring <paramref name="declared"/>) through the real tus endpoint.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(World w, string uploadId, string declared, string sent)
    {
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var client = new TusTestClient(http);
        var size = Encoding.UTF8.GetByteCount(declared);
        var metadata = new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = w.Run.ToString(), ["nodePath"] = "DCIM/a.jpg",
            ["sha256"] = "sha256:" + Hex(declared), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        };
        using var created = await client.CreateAsync("/uploads", size, metadata);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = new Uri(http.BaseAddress!, created.Headers.Location!);
        return await client.PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes(sent)), size);
    }

    private static Task<HttpResponseMessage> CompleteAsync(World w, object? body = null, string? bearer = null, Guid? run = null) =>
        DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{run ?? w.Run}/complete", body, bearer);

    private static Task<string?> RunColumnAsync(World w, string column) => TextAsync(w, $"SELECT \"{column}\"::text FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'");

    // Escenario: ejecucion sin errores
    [Fact]
    public async Task Completing_after_a_committed_upload_reports_completed_and_releases_everything()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        using var patch = await UploadAsync(w, await CurrentUploadIdAsync(w), Content, Content);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());
        Assert.Equal("Uploaded", await EntryColumnAsync(w, "State"));

        var response = await CompleteAsync(w);
        var report = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, report.GetProperty("stats").GetProperty("uploaded").GetInt64());
        Assert.Equal("Completed", await RunColumnAsync(w, "State"));
        Assert.Equal("Released", await TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" DESC LIMIT 1"));
        Assert.Equal(1, Convert.ToInt64(await RawAsync(w, $"SELECT count(*) FROM backup.backup_runs WHERE \"Id\" = '{w.Run}' AND \"CleanupCompletedAt\" IS NOT NULL")));
    }

    // Escenario: el evento se perdio y cuenta como subida
    [Fact]
    public async Task A_lost_UploadCommitted_event_still_counts_as_uploaded()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        w.Mute.Muted = true;
        using var patch = await UploadAsync(w, await CurrentUploadIdAsync(w), Content, Content);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());
        Assert.NotEqual("Uploaded", await EntryColumnAsync(w, "State"));

        var report = await JsonAsync(await CompleteAsync(w));

        Assert.Equal("completed", report.GetProperty("state").GetString());
        Assert.Equal(1, report.GetProperty("stats").GetProperty("uploaded").GetInt64());
        Assert.Equal("Uploaded", await EntryColumnAsync(w, "State"));
    }

    // Escenario: una subida pendiente se cancela en Ingest y el staging se borra
    [Fact]
    public async Task A_pending_upload_is_cancelled_in_Ingest_and_the_entry_ends_NotUploaded()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        var uploadId = await CurrentUploadIdAsync(w);

        var report = await JsonAsync(await CompleteAsync(w));

        Assert.Equal("completed_with_errors", report.GetProperty("state").GetString());
        Assert.Equal("NotUploaded", await EntryColumnAsync(w, "State"));
        Assert.Equal("Cancelled", await TextAsync(w, $"SELECT \"State\" FROM ingest.uploads WHERE \"Id\" = '{uploadId}'"));
        Assert.Equal("completed", await TextAsync(w, $"SELECT \"CancelReason\" FROM ingest.uploads WHERE \"Id\" = '{uploadId}'"));
        Assert.Equal("Released", await TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" DESC LIMIT 1"));
    }

    // Escenario: la ejecucion repetida devuelve el mismo informe y un solo evento y auditoria
    [Fact]
    public async Task A_repeated_complete_answers_the_same_report_and_audits_the_end_once()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);

        var first = await JsonAsync(await CompleteAsync(w));
        var second = await JsonAsync(await CompleteAsync(w));

        Assert.Equal(first.GetRawText(), second.GetRawText());
        Assert.Equal(1, (await AuditAsync(w.Host)).Count(a => a.Action == "backup.run.finished"));
    }

    // Escenario: el plan sin cerrar
    [Fact]
    public async Task Completing_in_Planning_answers_409_plan_not_finished()
    {
        await using var w = await StartAsync();

        var response = await CompleteAsync(w);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("plan_not_finished", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    // Escenario: otro Device
    [Fact]
    public async Task Another_Device_gets_404_run_not_found_and_an_access_denied_audit()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        var other = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: Guid.NewGuid());

        var response = await CompleteAsync(w, bearer: other);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("run_not_found", (await JsonAsync(response)).GetProperty("code").GetString());
        Assert.Contains(("backup.access.denied", "Denied"), await AuditAsync(w.Host));
        Assert.Equal("Uploading", await RunColumnAsync(w, "State"));
    }

    // Escenario: incidencias del cliente invalidas
    [Fact]
    public async Task A_client_issue_without_the_client_prefix_answers_400_invalid_request()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);

        var response = await CompleteAsync(w, new { clientIssues = new[] { new { source = "DCIM", path = "x", code = "name_conflict" } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", (await JsonAsync(response)).GetProperty("code").GetString());
    }

    // Issue 0249 (backup.md 7.1, Q78): the API exposes the last correct Run of each Job
    private static async Task<Guid> JobIdAsync(World w) => (Guid)(await RawAsync(w, $"SELECT \"JobId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"))!;

    private static DateTimeOffset? LastSuccess(JsonElement job)
    {
        Assert.True(job.TryGetProperty("lastSuccessfulRunAt", out var value), job.ToString());
        return value.ValueKind == JsonValueKind.Null ? null : value.GetDateTimeOffset();
    }

    /// <summary>The value as the three PWA reads give it (list, detail and Device status), which must agree.</summary>
    private static async Task<DateTimeOffset?> ReadLastSuccessAsync(World w)
    {
        async Task<JsonElement> Get(string path)
        {
            var response = await SendAsync(w.Host, HttpMethod.Get, path, null, w.LuciaPwa);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await JsonAsync(response);
        }
        var job = await JobIdAsync(w);
        var detail = LastSuccess(await Get($"/api/backup/jobs/{job}"));
        Assert.Equal(detail, LastSuccess(Assert.Single((await Get("/api/backup/jobs")).EnumerateArray())));
        Assert.Equal(detail, LastSuccess(Assert.Single((await Get($"/api/backup/devices/{w.Device}/status")).GetProperty("jobs").EnumerateArray())));
        return detail;
    }

    private static async Task<DateTimeOffset> StoredLastSuccessAsync(World w) =>
        new((DateTime)(await RawAsync(w, $"SELECT \"LastSuccessfulRunAt\" FROM backup.backup_jobs WHERE \"Id\" = '{await JobIdAsync(w)}'"))!);

    [Fact]
    public async Task A_Job_without_a_finished_Run_has_a_null_lastSuccessfulRunAt_and_the_Device_protocol_does_not_carry_it()
    {
        await using var w = await StartAsync();

        Assert.Null(await ReadLastSuccessAsync(w));

        var device = await DeviceAsync(w, HttpMethod.Get, "/api/backup/device/jobs", null);
        Assert.Equal(HttpStatusCode.OK, device.StatusCode);
        Assert.DoesNotContain("lastSuccessfulRunAt", await device.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_completed_Run_sets_lastSuccessfulRunAt()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        using var patch = await UploadAsync(w, await CurrentUploadIdAsync(w), Content, Content);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());

        Assert.Equal("completed", (await JsonAsync(await CompleteAsync(w))).GetProperty("state").GetString());

        var seen = await ReadLastSuccessAsync(w);
        Assert.Equal(await StoredLastSuccessAsync(w), seen!.Value, TimeSpan.FromMilliseconds(1)); // the protocol JSON keeps milliseconds
    }

    [Fact]
    public async Task A_completed_with_errors_Run_with_one_confirmed_upload_counts()
    {
        await using var w = await StartAsync();
        object Entry(string path) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(Content), mtime = Mtime(), sha256 = "sha256:" + Hex(Content) };
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries = new[] { Entry("a.jpg"), Entry("b.jpg") }, deletions = Array.Empty<object>() });
        Assert.True(batch.IsSuccessStatusCode, (await JsonAsync(batch)).ToString());
        Assert.Equal(HttpStatusCode.OK, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 2, deletionCount = 0 })).StatusCode);
        w.Entry = (Guid)(await RawAsync(w, $"SELECT \"EntryId\" FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' AND \"RelativePath\" = 'a.jpg'"))!;
        using var patch = await UploadAsync(w, await CurrentUploadIdAsync(w), Content, Content);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());

        Assert.Equal("completed_with_errors", (await JsonAsync(await CompleteAsync(w))).GetProperty("state").GetString());

        var seen = await ReadLastSuccessAsync(w);
        Assert.Equal(await StoredLastSuccessAsync(w), seen!.Value, TimeSpan.FromMilliseconds(1)); // the protocol JSON keeps milliseconds
    }

    [Fact]
    public async Task A_completed_with_errors_Run_with_every_upload_failed_does_not_count()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);

        Assert.Equal("completed_with_errors", (await JsonAsync(await CompleteAsync(w))).GetProperty("state").GetString());

        Assert.Null(await ReadLastSuccessAsync(w));
    }

    [Fact]
    public async Task A_user_without_access_never_reads_lastSuccessfulRunAt()
    {
        await using var w = await StartAsync();
        await PlanOneUploadAsync(w);
        using var patch = await UploadAsync(w, await CurrentUploadIdAsync(w), Content, Content);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(w)).StatusCode);
        Assert.NotNull(await ReadLastSuccessAsync(w));
        await SeedUserAsync(w.Host, "marco", IdentityRole.User);
        var marco = await LoginAsync(w.Host, "marco");

        foreach (var (path, status) in new[]
                 {
                     ($"/api/backup/jobs/{await JobIdAsync(w)}", HttpStatusCode.NotFound),
                     ($"/api/backup/jobs?userId={w.Lucia}", HttpStatusCode.Forbidden),
                     ($"/api/backup/devices/{w.Device}/status", HttpStatusCode.NotFound),
                     ("/api/backup/jobs", HttpStatusCode.OK),
                 })
        {
            var response = await SendAsync(w.Host, HttpMethod.Get, path, null, marco);
            Assert.Equal(status, response.StatusCode);
            Assert.DoesNotContain("lastSuccessfulRunAt", await response.Content.ReadAsStringAsync());
        }
    }
}
