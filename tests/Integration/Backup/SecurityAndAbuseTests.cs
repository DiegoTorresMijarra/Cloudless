using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceCloud.Backup.Application.Runs;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Integration.Tests.Ingest.Tus;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0133 (protocolo-backup.md 4, 8; ingest.md 5; backup.md 6.3, 6.12), integration layer (ADR-0017): security and abuse limits of the
/// backup protocol (C10, C11, C12/N11, N12, Q82) over PostgreSQL and the real tus endpoint.
/// </summary>
public sealed class SecurityAndAbuseTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const long GiB = 1024L * 1024 * 1024;

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Target { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required ScriptedBackupLockHook Hook { get; init; }
        public Guid Job { get; set; }
        public Guid Run { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
        }
    }

    private async Task<World> StartAsync(bool openRun = true)
    {
        var database = $"abuse_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-abuse-it", Guid.NewGuid().ToString("N"));
        var hook = new ScriptedBackupLockHook();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging }, configureServices: s =>
            {
                s.RemoveAll<IBackupLockHook>();
                s.AddSingleton<IBackupLockHook>(hook);
            });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var target = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        var w = new World
        {
            Host = host, Lucia = lucia, LuciaPwa = await LoginAsync(host, "lucia"), Target = target, Device = device,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device), Hook = hook,
        };
        if (openRun)
        {
            w.Job = await CreateJobAsync(w, "Fotos");
            w.Run = await OpenAsync(w, w.Job);
        }
        return w;
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static object JobBody(Guid device, Guid target, string name, string source = "DCIM") => new
    {
        deviceId = device, name, targetFolderId = target,
        sources = new[] { new { name = source, clientPath = "/storage/emulated/0/" + source } },
        schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
        deleteMode = "keep",
    };

    private static async Task<Guid> CreateJobAsync(World w, string name, string source = "DCIM")
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", JobBody(w.Device, w.Target, name, source), w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> DeviceAsync(OidcTestHost host, string token, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return host.SecureClient().SendAsync(request);
    }

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body) => DeviceAsync(w.Host, w.DeviceToken, method, path, body);

    private static async Task<Guid> OpenAsync(World w, Guid job)
    {
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.StatusCode == HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetGuid();
    }

    private static readonly DateTime Started = DateTime.UtcNow;
    private static string Mtime() => Started.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static object Entry(string path, string content) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static string ConnectionOf(OidcTestHost host) => host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(OidcTestHost host, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(host));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w.Host, sql))?.ToString();
    private static async Task<long> CountAsync(OidcTestHost host, string sql) => Convert.ToInt64(await RawAsync(host, sql));

    private static async Task ExecAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w.Host));
        await connection.OpenAsync();
        await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync();
    }

    private static async Task<List<(string Action, string Outcome)>> AuditAsync(OidcTestHost host)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(host));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"Action\", \"Details\"::text FROM audit.audit_entries ORDER BY \"At\"", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var list = new List<(string, string)>();
        while (await reader.ReadAsync()) list.Add((reader.GetString(0), JsonDocument.Parse(reader.GetString(1)).RootElement.GetProperty("outcome").GetString()!));
        return list;
    }

    private static string? OutcomeOf(string details) => JsonDocument.Parse(details).RootElement.GetProperty("outcome").GetString();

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

    private static async Task<JsonElement[]> PlanAsync(World w, params object[] entries)
    {
        var batch = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
        var body = await JsonAsync(batch);
        Assert.True(batch.StatusCode == HttpStatusCode.OK, body.ToString());
        var results = body.GetProperty("entries").EnumerateArray().Select(e => e.Clone()).ToArray();
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = entries.Length, deletionCount = 0 });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        return results;
    }

    private static async Task<Uri> TusCreateAsync(OidcTestHost host, string token, Guid run, string uploadId, string nodePath, string content)
    {
        var http = host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        var size = Encoding.UTF8.GetByteCount(content);
        using var created = await new TusTestClient(http).CreateAsync("/uploads", size, new Dictionary<string, string>
        {
            ["uploadId"] = uploadId, ["runId"] = run.ToString(), ["nodePath"] = nodePath,
            ["sha256"] = "sha256:" + Hex(content), ["size"] = size.ToString(), ["mtime"] = Mtime().Replace("Z", ".000Z"),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return new Uri(http.BaseAddress!, created.Headers.Location!);
    }

    // Escenario: C10, escape del DeviceRoot por la ruta
    [Fact]
    public async Task Paths_that_escape_the_DeviceRoot_are_invalid_path_a_backslash_is_a_literal_name_and_a_NFD_twin_is_name_conflict()
    {
        await using var w = await StartAsync();
        const string nfc = "caf\u00e9.jpg";
        const string nfd = "cafe\u0301.jpg";
        const string literal = "a\\..\\b.jpg";

        var entries = await PlanAsync(w, Entry("../../Familia/x.jpg", "x"), Entry("a/./b.jpg", "x"), Entry(literal, "lit"), Entry(nfc, "nfc"), Entry(nfd, "nfd"));

        Assert.Equal("error|error|upload|upload|error", string.Join('|', entries.Select(e => e.GetProperty("result").GetString())));
        Assert.Equal("invalid_path|invalid_path|||name_conflict",
            string.Join('|', entries.Select(e => e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "")));
        var uploadId = (await TextAsync(w, $"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}' AND \"RelativePath\" = '{literal.Replace("'", "''")}'"))!;
        var location = await TusCreateAsync(w.Host, w.DeviceToken, w.Run, uploadId, $"DCIM/{literal}", "lit");
        var http = w.Host.SecureClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", w.DeviceToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation("DeviceCloud-Protocol", "1");
        using var patch = await new TusTestClient(http).PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes("lit")), 3);
        Assert.True(patch.IsSuccessStatusCode, patch.StatusCode.ToString());
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (await CountAsync(w.Host, "SELECT count(*) FROM storage.nodes WHERE \"Name\" = 'a\\..\\b.jpg'") == 0)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "the literal-name file was never stored");
            await Task.Yield();
        }

        Assert.Equal("DCIM", await TextAsync(w, "SELECT p.\"Name\" FROM storage.nodes n JOIN storage.nodes p ON p.\"Id\" = n.\"ParentId\" WHERE n.\"Name\" = 'a\\..\\b.jpg'"));
        Assert.Equal(0, await CountAsync(w.Host, "SELECT count(*) FROM storage.nodes WHERE \"Name\" IN ('Familia', '..', '.', 'x.jpg', 'b.jpg')"));
        // Only the DeviceRoot hangs from the Space root, and only "DCIM" from the DeviceRoot: nothing was created outside the Device's tree.
        Assert.Equal(1, await CountAsync(w.Host, $"SELECT count(*) FROM storage.nodes WHERE \"ParentId\" = '{w.Target}'"));
        Assert.Equal("DCIM", await TextAsync(w, $"SELECT string_agg(\"Name\", ',') FROM storage.nodes WHERE \"ParentId\" = (SELECT \"Id\" FROM storage.nodes WHERE \"DeviceId\" = '{w.Device}' AND \"Kind\" = 'DeviceRoot')"));
    }

    // Escenario: identificadores de otro Device
    [Fact]
    public async Task Identifiers_of_another_Device_are_404_and_audited_for_the_manifest_replans_status_and_tus()
    {
        await using var w = await TusWorld.StartAsync(fixture);
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", JobBody(w.Pc, w.PersonalRoot, "Docs"), w.LuciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var open = await DeviceAsync(w.Host, w.PcToken, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);
        var run = (await JsonAsync(open)).GetProperty("id").GetGuid();
        var manifest = await DeviceAsync(w.Host, w.PcToken, HttpMethod.Post, $"/api/backup/runs/{run}/manifest", new { batchId = Guid.NewGuid(), entries = new[] { Entry("f0.jpg", "AAAA") }, deletions = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        var close = await DeviceAsync(w.Host, w.PcToken, HttpMethod.Post, $"/api/backup/runs/{run}/plan/close", new { batchCount = 1, entryCount = 1, deletionCount = 0 });
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        var entryId = Guid.Parse((await w.ScalarAsync($"SELECT \"EntryId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{run}'"))!.ToString()!);
        var uploadId = (await w.ScalarAsync($"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{run}'"))!.ToString()!;
        var location = await TusCreateAsync(w.Host, w.PcToken, run, uploadId, "DCIM/f0.jpg", "AAAA");
        var tusId = location.Segments[^1];
        var before = await w.OffsetOfAsync(uploadId);

        var asManifest = await DeviceAsync(w.Host, w.MovilToken, HttpMethod.Post, $"/api/backup/runs/{run}/manifest", new { batchId = Guid.NewGuid(), entries = new[] { Entry("g.jpg", "BBBB") }, deletions = Array.Empty<object>() });
        var asReplan = await DeviceAsync(w.Host, w.MovilToken, HttpMethod.Post, $"/api/backup/runs/{run}/replans", new { entryId, size = 4, mtime = Mtime(), sha256 = "sha256:" + Hex("AAAA") });
        var asStatus = await DeviceAsync(w.Host, w.MovilToken, HttpMethod.Get, $"/api/uploads/{uploadId}", null);
        using var patch = await w.Client(w.MovilToken).PatchAsync(location, 0, new MemoryStream(Encoding.UTF8.GetBytes("AAAA")), 4);

        await AssertErrorAsync(asManifest, HttpStatusCode.NotFound, "run_not_found");
        await AssertErrorAsync(asReplan, HttpStatusCode.NotFound, "run_not_found");
        await AssertErrorAsync(asStatus, HttpStatusCode.NotFound, "upload_not_found");
        Assert.Equal(HttpStatusCode.NotFound, patch.StatusCode);
        Assert.False(string.IsNullOrEmpty(tusId));
        var audit = await w.AuditAsync();
        Assert.Contains(audit, a => a.Action == "backup.access.denied" && OutcomeOf(a.Details) == "Denied");
        Assert.Contains(audit, a => a.Action == "ingest.access.denied" && OutcomeOf(a.Details) == "Denied");
        Assert.Equal(before, await w.OffsetOfAsync(uploadId));
        Assert.Equal(1, Convert.ToInt64(await w.ScalarAsync($"SELECT count(*) FROM backup.backup_run_entries WHERE \"RunId\" = '{run}'")));
    }

    // Escenario: C11, credenciales que no pueden gestionar Jobs
    [Fact]
    public async Task A_Device_session_is_session_kind_not_allowed_and_a_Token_or_an_OAuthClient_session_is_interactive_session_required_on_job_management()
    {
        await using var w = await StartAsync(openRun: false);
        var job = await CreateJobAsync(w, "Fotos");
        var token = await SeedTokenAsync(w.Host, new UserId(w.Lucia));
        var oauth = await w.Host.MintAsync("oauth_client", userId: w.Lucia);

        foreach (var (bearer, code) in new[] { (w.DeviceToken, "session_kind_not_allowed"), (token, "interactive_session_required"), (oauth, "interactive_session_required") })
        {
            await AssertErrorAsync(await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", JobBody(w.Device, w.Target, "Otro"), bearer), HttpStatusCode.Forbidden, code);
            var put = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{job}") { Content = System.Net.Http.Json.JsonContent.Create(JobBody(w.Device, w.Target, "Renombrado")) };
            put.Headers.Authorization = new("Bearer", bearer);
            put.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            await AssertErrorAsync(await w.Host.SecureClient().SendAsync(put), HttpStatusCode.Forbidden, code);
        }

        Assert.Equal(1, await CountAsync(w.Host, "SELECT count(*) FROM backup.backup_jobs"));
        Assert.Equal("Fotos", await TextAsync(w, "SELECT \"Name\" FROM backup.backup_jobs"));
        // POST and PUT of the same credential share the aggregation key (same actor, reason and target): one aggregated entry per credential.
        var denied = (await AuditAsync(w.Host)).Where(a => a.Action == "backup.access.denied").ToList();
        Assert.Equal(3, denied.Count);
        Assert.All(denied, d => Assert.Equal("Denied", d.Outcome));
    }

    // Escenario: C12/N11, DoS del staging
    [Fact]
    public async Task Two_Devices_creating_2_GiB_uploads_at_once_with_3_GiB_of_margin_admit_one_and_refuse_the_other_with_staging_full()
    {
        await using var w = await TusWorld.StartAsync(fixture, freeBytes: 5 * GiB + 3 * GiB);
        var movil = w.Client(w.MovilToken);
        var pc = w.Client(w.PcToken);
        var a = await w.RegisterAsync(w.Movil, 2 * GiB, name: "big-a");
        var b = await w.RegisterAsync(w.Pc, 2 * GiB, name: "big-b");
        var inside = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var first = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != "admission" || Interlocked.Exchange(ref first, 1) != 0) return;
            inside.SetResult();
            await release.Task;
        };

        var creationA = movil.CreateAsync("/uploads", 2 * GiB, TusWorld.Metadata(a));
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var creationB = pc.CreateAsync("/uploads", 2 * GiB, TusWorld.Metadata(b));
        await w.WaitForBlockedBackendAsync();
        release.SetResult();
        using var responseA = await creationA;
        using var responseB = await creationB;

        Assert.Equal(HttpStatusCode.Created, responseA.StatusCode);
        await TusWorld.AssertProblemAsync(responseB, HttpStatusCode.ServiceUnavailable, "staging_full");
        Assert.Equal(1, Convert.ToInt64(await w.ScalarAsync("SELECT count(*) FROM ingest.uploads WHERE \"State\" = 'Receiving'")));
        var committed = Convert.ToInt64(await w.ScalarAsync("SELECT COALESCE(sum(\"Size\"), 0) FROM ingest.uploads WHERE \"State\" = 'Receiving'"));
        Assert.True(committed <= 3 * GiB, $"committed staging {committed} leaves less than the minimum free");
        Assert.Equal("Ready", await w.StateAsync(b.UploadId));
    }

    // Escenario: N12, límite diario atómico
    [Fact]
    public async Task With_nine_Runs_in_24_hours_two_Jobs_opened_at_once_give_one_201_and_one_429_run_limit_exceeded()
    {
        await using var w = await StartAsync(openRun: false);
        var one = await CreateJobAsync(w, "Fotos");
        var two = await CreateJobAsync(w, "Docs", "Docs");
        for (var i = 0; i < 9; i++)
        {
            var id = await OpenAsync(w, one);
            Assert.Equal(HttpStatusCode.NoContent, (await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{id}/cancel", new { failed = false })).StatusCode);
        }
        var holding = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var paused = 0;
        w.Hook.OnLock = async (point, _, _) =>
        {
            if (point != BackupLockPoints.Device || Interlocked.Increment(ref paused) != 1) return;
            holding.SetResult();
            await release.Task;
        };

        Task<HttpResponseMessage> Open(Guid job) => DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = job, trigger = "manual" });
        var first = Open(one);
        await holding.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var second = Open(two);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (await CountAsync(w.Host, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND wait_event = 'advisory'") == 0)
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "the second request never waited for the Device lock");
            await Task.Yield();
        }
        release.SetResult();
        var (a, b) = (await first, await second);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.TooManyRequests], new[] { a.StatusCode, b.StatusCode }.OrderBy(s => (int)s).ToArray());
        var rejected = a.StatusCode == HttpStatusCode.TooManyRequests ? a : b;
        Assert.Equal("run_limit_exceeded", (await JsonAsync(rejected)).GetProperty("code").GetString());
        Assert.Equal(10, await CountAsync(w.Host, "SELECT count(*) FROM backup.backup_runs"));
    }

    // Escenario: Q82, una lectura no mantiene viva la Ejecución
    [Fact]
    public async Task Polling_a_Run_read_only_does_not_keep_it_alive_and_AbandonInactiveRuns_abandons_it_and_releases_the_reservation()
    {
        await using var w = await StartAsync();
        await PlanAsync(w, Entry("f0.jpg", "AAAA"));
        var uploadId = (await TextAsync(w, $"SELECT \"UploadId\"::text FROM backup.backup_run_entries WHERE \"RunId\" = '{w.Run}'"))!;
        await TusCreateAsync(w.Host, w.DeviceToken, w.Run, uploadId, "DCIM/f0.jpg", "AAAA");
        await ExecAsync(w, $"UPDATE backup.backup_runs SET \"LastActivityAt\" = now() - interval '7 hours' WHERE \"Id\" = '{w.Run}'");
        await ExecAsync(w, "UPDATE ingest.uploads SET \"LastActivityAt\" = now() - interval '7 hours'");

        for (var i = 0; i < 3; i++)
        {
            var read = await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}", null);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }
        var result = await InScopeAsync(w.Host, sp => sp.GetRequiredService<AbandonInactiveRuns>().ExecuteAsync(default));

        Assert.Equal(1, result.Inactive);
        Assert.Equal("Abandoned", await TextAsync(w, $"SELECT \"State\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
        Assert.Equal("inactive", await TextAsync(w, $"SELECT \"EndReason\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'"));
        Assert.Equal("Released", await TextAsync(w, "SELECT \"State\" FROM storage.quota_reservations ORDER BY \"CreatedAt\" DESC LIMIT 1"));
        Assert.Equal("abandoned", (await JsonAsync(await DeviceAsync(w, HttpMethod.Get, $"/api/backup/runs/{w.Run}", null))).GetProperty("state").GetString());
    }
}
