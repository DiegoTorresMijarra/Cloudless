using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Backup.Contracts;
using DeviceCloud.Backup.Infrastructure;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Backup.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0128 (backup.md 8.2, Q43), integration layer (ADR-0017): the Job lifecycle, the Run start and end and the denials are audited with the
/// principal, outcome and details of the documentation, with nothing sensitive and the denials aggregated. The deletion actions are checked in
/// <see cref="PendingDeletionTests"/>, the cancel by a superadmin in <see cref="RunQueriesHttpTests"/>.
/// </summary>
public sealed class BackupAuditCoverageTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    internal const string ClientPath = "/home/lucia/Fotos";

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required Guid LuciaRoot { get; init; }
        public required string LuciaPwa { get; init; }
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

    private async Task<World> StartAsync(TimeProvider? clock = null)
    {
        var database = $"bac_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, clock: clock, settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" },
            configureServices: s => { s.RemoveAll<IBackupLockHook>(); s.AddSingleton<IBackupLockHook>(new ScriptedBackupLockHook()); });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var root = await InScopeAsync(host, async sp => (await sp.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value);
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Lucia = lucia, LuciaRoot = root, LuciaPwa = await LoginAsync(host, "lucia"), Device = device,
            DeviceToken = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
    }

    private static async Task<T> InScopeAsync<T>(OidcTestHost host, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static object JobBody(World w, string name = "Fotos") => new
    {
        deviceId = w.Device, name, targetFolderId = w.LuciaRoot,
        sources = new[] { new { name = "DCIM", clientPath = ClientPath } },
        schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
        deleteMode = "keep",
    };

    private static Task<HttpResponseMessage> DeviceAsync(World w, HttpMethod method, string path, object? body, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", bearer ?? w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        return w.Host.SecureClient().SendAsync(request);
    }

    private static async Task<Guid> CreateJobAsync(World w)
    {
        var created = await SendAsync(w.Host, HttpMethod.Post, "/api/backup/jobs", JobBody(w), w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        w.Job = (await JsonAsync(created)).GetProperty("id").GetGuid();
        return w.Job;
    }

    private static async Task OpenRunAsync(World w)
    {
        var open = await DeviceAsync(w, HttpMethod.Post, "/api/backup/runs", new { jobId = w.Job, trigger = "manual" });
        var body = await JsonAsync(open);
        Assert.True(open.IsSuccessStatusCode, body.ToString());
        w.Run = body.GetProperty("id").GetGuid();
    }

    private static async Task<List<AuditEntry>> EntriesAsync(World w, string? prefix = null) =>
        (await InScopeAsync(w.Host, sp => sp.GetRequiredService<AuditDbContext>().Entries.AsNoTracking().OrderBy(e => e.At).ToListAsync()))
        .Where(e => prefix is null || e.Action.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    private static async Task<AuditEntry> SingleAsync(World w, string action) => Assert.Single(await EntriesAsync(w), e => e.Action == action);

    private static JsonElement Data(AuditEntry e) => JsonDocument.Parse(e.DetailsJson).RootElement.GetProperty("data");

    private static void AssertUser(World w, AuditEntry e, string outcome = "Succeeded")
    {
        Assert.Equal("User", e.PrincipalType);
        Assert.Equal(w.Lucia, e.PrincipalId);
        Assert.Equal(outcome, e.Outcome, ignoreCase: true);
    }

    private static string Hex(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static string Mtime() => DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
    private static object File(string path, string content) => new { source = "DCIM", path, size = Encoding.UTF8.GetByteCount(content), mtime = Mtime(), sha256 = "sha256:" + Hex(content) };

    private static async Task SeedFileAsync(World w, string name, string content)
    {
        await using var connection = new NpgsqlConnection(w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]);
        await connection.OpenAsync();
        var root = (Guid)(await new NpgsqlCommand($"SELECT \"DeviceRootNodeId\" FROM backup.backup_runs WHERE \"Id\" = '{w.Run}'", connection).ExecuteScalarAsync())!;
        await InScopeAsync(w.Host, async sp =>
        {
            var ingestion = sp.GetRequiredService<IStorageIngestion>();
            var principal = new CurrentPrincipal(PrincipalType.Device, w.Device, w.Lucia, GlobalRole.User, null, Guid.NewGuid(), SessionKind.Device);
            var folder = Assert.IsType<FolderResult.Ok>(await ingestion.EnsureFolderPathAsync(principal, root, "DCIM", default));
            var bytes = Encoding.UTF8.GetBytes(content);
            Assert.Equal(BlobStoreResult.Stored, await ingestion.StoreBlobAsync(Hex(content), new MemoryStream(bytes), bytes.Length, default));
            Assert.IsType<CommitVersionResult.Created>(await ingestion.CommitVersionAsync(principal, new CommitVersionRequest(folder.FolderNodeId, name, Hex(content), bytes.Length, DateTimeOffset.UtcNow.AddHours(-3), w.Device), default));
            return 0;
        });
    }

    /// <summary>A Run whose three files are already in the Cloud: the plan links them and the Run completes with 3 client issues.</summary>
    private static async Task<JsonElement> CompletedRunAsync(World w)
    {
        await CreateJobAsync(w);
        await OpenRunAsync(w);
        for (var i = 1; i <= 3; i++) await SeedFileAsync(w, $"s{i}.jpg", $"L{i}");
        var manifest = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest",
            new { batchId = Guid.NewGuid(), entries = new[] { File("c1.jpg", "L1"), File("c2.jpg", "L2"), File("c3.jpg", "L3") }, deletions = Array.Empty<object>() });
        Assert.True(manifest.IsSuccessStatusCode, (await JsonAsync(manifest)).ToString());
        var close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = 1, entryCount = 3, deletionCount = 0 });
        Assert.True(close.IsSuccessStatusCode, (await JsonAsync(close)).ToString());
        var issues = Enumerable.Range(1, 3).Select(i => new { source = "DCIM", path = $"{ClientPath}/bad{i}.jpg", code = "client_read_failed" }).ToArray();
        var complete = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/complete", new { clientIssues = issues });
        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        return await JsonAsync(complete);
    }

    // Escenario: catalogo completo (Job)
    [Fact]
    public async Task The_Job_lifecycle_is_audited_with_the_User_the_Job_as_target_and_no_client_path()
    {
        await using var w = await StartAsync();
        var job = await CreateJobAsync(w);
        var put = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/jobs/{job}") { Content = System.Net.Http.Json.JsonContent.Create(JobBody(w, "Renombrado")) };
        put.Headers.Authorization = new("Bearer", w.LuciaPwa);
        put.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, (await w.Host.SecureClient().SendAsync(put)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{job}/disable", null, w.LuciaPwa)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{job}/enable", null, w.LuciaPwa)).StatusCode);
        Assert.True((await SendAsync(w.Host, HttpMethod.Post, $"/api/backup/jobs/{job}/run-now", null, w.LuciaPwa)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(w.Host, HttpMethod.Delete, $"/api/backup/jobs/{job}", null, w.LuciaPwa)).StatusCode);

        var created = await SingleAsync(w, BackupAuditActions.JobCreated);
        AssertUser(w, created);
        Assert.Equal(job, created.TargetId);
        Assert.Equal("1", Data(created).GetProperty("revision").ToString());
        Assert.Equal("Fotos", Data(created).GetProperty("name").GetString());
        Assert.Equal(w.Device.ToString(), Data(created).GetProperty("deviceId").GetString());
        var updated = await SingleAsync(w, BackupAuditActions.JobUpdated);
        AssertUser(w, updated);
        Assert.Equal("2", Data(updated).GetProperty("revision").ToString());
        Assert.Equal("Renombrado", Data(updated).GetProperty("name").GetString());
        var disabled = await SingleAsync(w, BackupAuditActions.JobDisabled);
        AssertUser(w, disabled);
        Assert.Equal(job, disabled.TargetId);
        var enabled = await SingleAsync(w, BackupAuditActions.JobEnabled);
        AssertUser(w, enabled);
        Assert.Equal(job, enabled.TargetId);
        var requested = await SingleAsync(w, BackupAuditActions.JobRunRequested);
        AssertUser(w, requested);
        Assert.Equal(job, requested.TargetId);
        var deleted = await SingleAsync(w, BackupAuditActions.JobDeleted);
        AssertUser(w, deleted);
        Assert.Equal(job, deleted.TargetId);
        Assert.All(await EntriesAsync(w, "backup."), e => Assert.DoesNotContain("/home/lucia", e.DetailsJson));
    }

    // Escenarios: inicio y fin de una Ejecucion; sin datos sensibles
    [Fact]
    public async Task A_completed_Run_leaves_one_started_one_finished_with_state_and_stats_and_one_storage_version_per_Version()
    {
        await using var w = await StartAsync();
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        var report = await CompletedRunAsync(w);
        Assert.Equal("completed_with_errors", report.GetProperty("state").GetString());
        var rootToken = await LoginAsync(w.Host, "root");

        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/audit?action=backup.*&limit=200", null, rootToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(1, items.Count(i => i.GetProperty("action").GetString() == BackupAuditActions.RunStarted));
        Assert.Equal(1, items.Count(i => i.GetProperty("action").GetString() == BackupAuditActions.RunFinished));
        var started = await SingleAsync(w, BackupAuditActions.RunStarted);
        Assert.Equal("Device", started.PrincipalType);
        Assert.Equal(w.Device, started.PrincipalId);
        Assert.Equal(w.Lucia, started.PrincipalUserId);
        Assert.Equal("Succeeded", started.Outcome, ignoreCase: true);
        Assert.Equal(w.Run, started.TargetId);
        Assert.Equal(w.Job.ToString(), Data(started).GetProperty("jobId").GetString());
        Assert.Equal("manual", Data(started).GetProperty("trigger").GetString());
        var finished = await SingleAsync(w, BackupAuditActions.RunFinished);
        Assert.Equal("Device", finished.PrincipalType);
        Assert.Equal(w.Device, finished.PrincipalId);
        Assert.Equal("Succeeded", finished.Outcome, ignoreCase: true);
        Assert.Equal(w.Run, finished.TargetId);
        var data = Data(finished);
        Assert.Equal("completedwitherrors", data.GetProperty("state").GetString());
        Assert.Equal("3", data.GetProperty("linked").ToString());
        Assert.Equal("3", data.GetProperty("errors").ToString());
        // The Versions are audited by Storage, one per Version: 3 seeded by the earlier Run and 3 linked by this one.
        Assert.Equal(6, (await EntriesAsync(w, "storage.version.")).Count(e => e.Action == StorageAuditActions.VersionCreated));
    }

    [Fact]
    public async Task No_audit_entry_carries_a_client_path_a_file_hash_or_a_token()
    {
        await using var w = await StartAsync();
        await CompletedRunAsync(w);
        var entries = await EntriesAsync(w);
        Assert.Contains(entries, e => e.Action == BackupAuditActions.RunFinished);

        foreach (var e in entries)
        {
            Assert.DoesNotContain("/home/lucia", e.DetailsJson);
            Assert.DoesNotContain(w.DeviceToken, e.DetailsJson);
            Assert.DoesNotContain(w.LuciaPwa, e.DetailsJson);
            // storage.version.created carries blobHash by design (storage.md 6.x): the hash rule applies to what Backup and Ingest write.
            if (e.Action.StartsWith("storage.", StringComparison.Ordinal)) continue;
            Assert.False(Regex.IsMatch(e.DetailsJson, "[0-9a-f]{64}"), $"{e.Action} carries a 64-hex value: {e.DetailsJson}");
        }
    }

    // Escenario: denegaciones agregadas
    [Fact]
    public async Task Fifty_requests_for_a_Run_of_another_Device_are_one_aggregated_backup_access_denied_with_count_50()
    {
        await using var w = await StartAsync(new MidWindowClock());
        await CreateJobAsync(w);
        await OpenRunAsync(w);
        var movil = await w.Host.MintAsync("device", userId: w.Lucia, deviceId: Guid.NewGuid());
        for (var i = 0; i < 50; i++)
        {
            var response = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/complete", null, movil);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var denied = Assert.Single(await EntriesAsync(w), e => e.Action == BackupAuditActions.AccessDenied);

        Assert.Equal("Device", denied.PrincipalType);
        Assert.Equal("Denied", denied.Outcome, ignoreCase: true);
        Assert.Equal(50, denied.RepeatCount);
        Assert.Equal("run_not_found", Data(denied).GetProperty("reason").GetString());
    }

    // Escenario: permiso denegado en la consulta
    [Fact]
    public async Task A_user_role_querying_the_audit_gets_403()
    {
        await using var w = await StartAsync();
        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/audit?action=backup.*", null, w.LuciaPwa);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Q43: volume of the audit for a Run of 10 000 new files (recorded, the decision does not change).
    [DeviceCloud.Integration.Tests.Authorization.PerformanceFact]
    public async Task A_Run_of_10000_new_files_leaves_10000_versions_one_started_and_one_finished_and_the_size_is_recorded()
    {
        await using var w = await StartAsync();
        await CreateJobAsync(w);
        await OpenRunAsync(w);
        await SeedFileAsync(w, "seed.jpg", "L1");
        const int files = 10_000, batch = 1000;
        for (var b = 0; b < files / batch; b++)
        {
            var entries = Enumerable.Range(b * batch, batch).Select(i => File($"f{i:D5}.jpg", "L1")).ToArray();
            var response = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/manifest", new { batchId = Guid.NewGuid(), entries, deletions = Array.Empty<object>() });
            Assert.True(response.IsSuccessStatusCode, (await JsonAsync(response)).ToString());
        }
        // The close links in internal batches within a time budget (202 linking) and the agent repeats it until it answers 200.
        var started = System.Diagnostics.Stopwatch.StartNew();
        var rounds = 0;
        HttpResponseMessage close;
        do
        {
            close = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/plan/close", new { batchCount = files / batch, entryCount = files, deletionCount = 0 });
            Assert.True(close.IsSuccessStatusCode, (await JsonAsync(close)).ToString());
            rounds++;
        } while (close.StatusCode == HttpStatusCode.Accepted && rounds < 100);
        Console.WriteLine($"Q43 close rounds={rounds} elapsed={started.Elapsed}");
        var complete = await DeviceAsync(w, HttpMethod.Post, $"/api/backup/runs/{w.Run}/complete", new { clientIssues = Array.Empty<object>() });
        Assert.True(complete.IsSuccessStatusCode, (await JsonAsync(complete)).ToString());

        var entriesAudited = await EntriesAsync(w);
        var versions = entriesAudited.Count(e => e.Action == StorageAuditActions.VersionCreated);
        var connection = w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"];
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        var size = (long)(await new NpgsqlCommand("SELECT pg_total_relation_size('audit.audit_entries')", c).ExecuteScalarAsync())!;
        var rows = (long)(await new NpgsqlCommand("SELECT count(*) FROM audit.audit_entries", c).ExecuteScalarAsync())!;
        Console.WriteLine($"Q43 volume: rows={rows} versions={versions} started={entriesAudited.Count(e => e.Action == BackupAuditActions.RunStarted)} finished={entriesAudited.Count(e => e.Action == BackupAuditActions.RunFinished)} sizeBytes={size} bytesPerRow={size / Math.Max(rows, 1)}");
        Assert.Equal(files + 1, versions); // +1 for the seed file
        Assert.Equal(1, entriesAudited.Count(e => e.Action == BackupAuditActions.RunStarted));
        Assert.Equal(1, entriesAudited.Count(e => e.Action == BackupAuditActions.RunFinished));
    }

    // Escenario: catalogo completo
    [Fact]
    public void Every_Backup_audit_action_is_listed_with_the_class_that_provokes_it()
    {
        var covered = new Dictionary<string, string>
        {
            [BackupAuditActions.JobCreated] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.JobUpdated] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.JobDeleted] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.JobEnabled] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.JobDisabled] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.JobRunRequested] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.RunStarted] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.RunFinished] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.AccessDenied] = nameof(BackupAuditCoverageTests),
            [BackupAuditActions.RunCancelledBySuperadmin] = nameof(RunQueriesHttpTests),
            [BackupAuditActions.DeletionPending] = nameof(PendingDeletionTests),
            [BackupAuditActions.DeletionConfirmed] = nameof(PendingDeletionTests),
            [BackupAuditActions.DeletionRejected] = nameof(PendingDeletionTests),
            [BackupAuditActions.DeletionExpired] = nameof(PendingDeletionTests),
            [BackupAuditActions.DeviceSettingsUpdated] = nameof(DeviceSettingsEndpointsTests),
            [BackupAuditActions.RestoreContentRead] = nameof(RestoreEndpointsTests),
        };
        var constants = typeof(BackupAuditActions).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        Assert.Equal(constants.Order(), covered.Keys.Order());
    }
}
