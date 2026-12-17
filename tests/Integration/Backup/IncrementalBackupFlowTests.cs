using System.Net;
using System.Text;
using DeviceCloud.Contracts.Backup.V1;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Tests.Tus;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0131 (protocolo-backup.md 4, ADR-0013), end-to-end layer (ADR-0017): a simulated agent drives the whole incremental backup over HTTP against PostgreSQL and the file system.</summary>
public sealed class IncrementalBackupFlowTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required Guid Lucia { get; init; }
        public required string LuciaPwa { get; init; }
        public required Guid Device { get; init; }
        public required string DeviceToken { get; init; }
        public required string Dir { get; init; }
        public required Guid JobId { get; init; }
        public required SimulatedBackupAgent Agent { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    private async Task<World> StartAsync(string deleteMode = "keep", Action<string>? seed = null)
    {
        var database = $"flow_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var staging = Path.Combine(Path.GetTempPath(), "devicecloud-flow-it", Guid.NewGuid().ToString("N"));
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Ingest:Staging:RootPath"] = staging });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var luciaPwa = await LoginAsync(host, "lucia");
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var target = (await scope.ServiceProvider.GetRequiredService<DeviceCloud.Storage.Application.Spaces.PersonalSpaces>().EnsureAsync(lucia, default))!.RootNodeId.Value;
        var device = Guid.NewGuid();
        var token = await host.MintAsync("device", userId: lucia, deviceId: device);
        var dir = Path.Combine(Path.GetTempPath(), "devicecloud-flow-src", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        seed?.Invoke(dir);
        var partial = new World { Host = host, Lucia = lucia, LuciaPwa = luciaPwa, Device = device, DeviceToken = token, Dir = dir, JobId = Guid.Empty, Agent = null! };
        await RawAsync(partial, $"UPDATE identity.devices SET \"Name\" = 'Móvil' WHERE \"Id\" = '{device}'");
        var created = await SendAsync(host, HttpMethod.Post, "/api/backup/jobs", new
        {
            deviceId = device, name = "Móvil", targetFolderId = target,
            sources = new[] { new { name = "DCIM", clientPath = dir } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode,
        }, luciaPwa);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var jobId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        return new World
        {
            Host = host, Lucia = lucia, LuciaPwa = luciaPwa, Device = device, DeviceToken = token, Dir = dir, JobId = jobId,
            Agent = new SimulatedBackupAgent(host, token, jobId, "DCIM", dir, propagateDeletions: deleteMode == "propagate"),
        };
    }

    private static readonly DateTime Base = DateTime.UtcNow.AddHours(-5);

    private static void Put(string dir, string rel, string content, int minutes = 0)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, Base.AddMinutes(minutes));
    }

    private static void Seed50(string dir)
    {
        for (var i = 0; i < 49; i++) Put(dir, $"{(i % 5 == 0 ? "Camera" : "Screens")}/f{i:D2}.jpg", $"content-{i}-" + new string('x', i * 7), i);
        Put(dir, "Camera/empty.txt", "", 60);
    }

    private static string ConnectionOf(World w) => w.Host.Factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["ConnectionStrings:DeviceCloud"]!;

    private static async Task<object?> RawAsync(World w, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        var value = await new NpgsqlCommand(sql, connection).ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    private static async Task<long> CountAsync(World w, string sql) => Convert.ToInt64(await RawAsync(w, sql));
    private static async Task<string?> TextAsync(World w, string sql) => (await RawAsync(w, sql))?.ToString();

    private const string Tree = """
        WITH RECURSIVE p AS (
            SELECT "Id", "Name"::text AS path, "State"::text AS state FROM storage.nodes WHERE "Name" = 'Móvil' AND "DeviceId" IS NOT NULL
            UNION ALL
            SELECT n."Id", p.path || '/' || n."Name", n."State"::text FROM storage.nodes n JOIN p ON n."ParentId" = p."Id")
        """;

    /// <summary>Current Versions under the DeviceRoot as path to blob hash.</summary>
    private static async Task<Dictionary<string, string>> CurrentAsync(World w)
    {
        var result = new Dictionary<string, string>();
        await using var connection = new NpgsqlConnection(ConnectionOf(w));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Tree + " SELECT p.path, trim(v.\"BlobHash\") FROM p JOIN storage.file_versions v ON v.\"NodeId\" = p.\"Id\" WHERE v.\"IsCurrent\" AND p.state = 'Active'", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result[reader.GetString(0)] = reader.GetString(1);
        return result;
    }

    private static Task<long> VersionCountAsync(World w) =>
        CountAsync(w, Tree + " SELECT count(*) FROM p JOIN storage.file_versions v ON v.\"NodeId\" = p.\"Id\"");

    private static Task<string?> RunStateAsync(World w, Guid run) => TextAsync(w, $"SELECT \"State\" FROM backup.backup_runs WHERE \"Id\" = '{run}'");

    private static async Task AssertMirrorsSourceAsync(World w)
    {
        var current = await CurrentAsync(w);
        var expected = Directory.EnumerateFiles(w.Dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => "Móvil/DCIM/" + Path.GetRelativePath(w.Dir, f).Replace('\\', '/'), SimulatedBackupAgent.HashOf);
        Assert.Equal(expected.OrderBy(k => k.Key), current.OrderBy(k => k.Key));
    }

    // Escenario: primera copia
    [Fact]
    public async Task The_first_copy_of_50_files_creates_50_Versions_with_the_source_hashes_and_releases_the_reservation()
    {
        await using var w = await StartAsync(seed: Seed50);

        var outcome = await w.Agent.RunOnceAsync();

        Assert.Equal(RunState.Completed, outcome.Report!.State);
        Assert.Equal(50, outcome.Sent);
        Assert.Equal(50, outcome.Uploaded);
        Assert.Equal(50, await VersionCountAsync(w));
        await AssertMirrorsSourceAsync(w);
        Assert.Equal(50, (await CurrentAsync(w)).Keys.Count(k => k.StartsWith("Móvil/DCIM/", StringComparison.Ordinal)));
        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM storage.quota_reservations WHERE \"State\" <> 'Released'"));
        Assert.True(await CountAsync(w, "SELECT count(*) FROM storage.quota_reservations") >= 1);
    }

    // Escenario: segunda copia sin cambios
    [Fact]
    public async Task A_second_copy_without_changes_sends_nothing_and_creates_no_Version()
    {
        await using var w = await StartAsync(seed: Seed50);
        await w.Agent.RunOnceAsync();

        var second = await w.Agent.RunOnceAsync();

        Assert.Equal(RunState.Completed, second.Report!.State);
        Assert.Equal(0, second.Sent);
        Assert.Equal(50, second.Prefiltered);
        Assert.Equal(50, await VersionCountAsync(w));

        // An agent that lost its index sends everything and the server answers unchanged for all.
        var amnesiac = new SimulatedBackupAgent(w.Host, w.DeviceToken, w.JobId, "DCIM", w.Dir, propagateDeletions: false);
        var third = await amnesiac.RunOnceAsync();
        Assert.Equal(50, third.Sent);
        Assert.Equal(50, third.Unchanged);
        Assert.Equal(0, third.Uploaded);
        Assert.Equal(50, await VersionCountAsync(w));
    }

    // Escenario: cambios y renombrados
    [Fact]
    public async Task Changes_renames_and_deletions_create_3_Versions_link_the_rename_and_trash_3_Nodes()
    {
        await using var w = await StartAsync("propagate", Seed50);
        await w.Agent.RunOnceAsync();
        var oldRenamed = "Camera/f05.jpg";
        var modified = new[] { "Camera/f10.jpg", "Screens/f01.jpg", "Screens/f02.jpg" };
        var modifiedBytes = 0L;
        foreach (var rel in modified)
        {
            var content = "changed-" + rel + new string('y', 33);
            Put(w.Dir, rel, content, 120);
            modifiedBytes += Encoding.UTF8.GetByteCount(content);
        }
        File.Move(Path.Combine(w.Dir, oldRenamed), Path.Combine(w.Dir, "Camera/renamed.jpg"));
        File.Delete(Path.Combine(w.Dir, "Screens/f03.jpg"));
        File.Delete(Path.Combine(w.Dir, "Screens/f04.jpg"));
        var versionsBefore = await VersionCountAsync(w);

        var outcome = await w.Agent.RunOnceAsync();

        Assert.Equal(RunState.Completed, outcome.Report!.State);
        Assert.Equal(3, outcome.Uploaded);
        Assert.Equal(1, outcome.Linked);
        Assert.Equal(modifiedBytes, outcome.BytesSent);
        Assert.Equal(3, outcome.SentDeletions);
        Assert.Equal(versionsBefore + 3 + 1, await VersionCountAsync(w)); // 3 modified + the link of the renamed path
        Assert.Equal(3, await CountAsync(w, Tree + " SELECT count(*) FROM p WHERE state = 'Trashed'"));
        Assert.Equal(3, outcome.Report.Stats.Deleted);
        await AssertMirrorsSourceAsync(w);
    }

    // Escenario: corte y reanudación
    [Fact]
    public async Task A_cut_200_MiB_upload_resumes_the_same_Run_from_the_HEAD_offset_and_finishes()
    {
        await using var w = await StartAsync();
        const long size = 200L * 1024 * 1024;
        var data = new TusGeneratedData(size);
        await using (var file = File.Create(Path.Combine(w.Dir, "video.mp4")))
        await using (var source = data.OpenAt(0)) await source.CopyToAsync(file);
        File.SetLastWriteTimeUtc(Path.Combine(w.Dir, "video.mp4"), Base);
        w.Agent.CutAfterBytes = 100L * 1024 * 1024;

        var first = await w.Agent.RunOnceAsync();

        Assert.True(first.Interrupted);
        Assert.Equal(100L * 1024 * 1024, first.BytesSent);
        Assert.Equal("uploading", (await RunStateAsync(w, first.RunId))!.ToLowerInvariant());
        Assert.Equal(0, await VersionCountAsync(w));

        w.Agent.CutAfterBytes = null;
        var second = await w.Agent.RunOnceAsync();

        Assert.True(second.Resumed);
        Assert.Equal(first.RunId, second.RunId);
        Assert.Equal(size - 100L * 1024 * 1024, second.BytesSent);
        Assert.Equal(RunState.Completed, second.Report!.State);
        var current = await CurrentAsync(w);
        Assert.Equal(data.Sha256Hex(), current["Móvil/DCIM/video.mp4"]);
    }

    // Escenario: cuota insuficiente
    [Fact]
    public async Task Insufficient_quota_closes_with_507_and_missingBytes_fails_the_Run_and_transfers_nothing()
    {
        await using var w = await StartAsync(seed: Seed50);
        await RawAsync(w, $"INSERT INTO storage.user_quotas (\"UserId\", \"QuotaBytes\") VALUES ('{w.Lucia}', 1000) ON CONFLICT (\"UserId\") DO UPDATE SET \"QuotaBytes\" = 1000");

        var outcome = await w.Agent.RunOnceAsync();

        Assert.Equal(HttpStatusCode.InsufficientStorage, outcome.CloseStatus);
        Assert.Equal("quota_exceeded", outcome.CloseBody!.Value.GetProperty("code").GetString());
        var scope = outcome.CloseBody.Value.GetProperty("scopes").EnumerateArray().First();
        Assert.True(scope.GetProperty("missingBytes").GetInt64() > 0);
        Assert.Equal("failed", (await RunStateAsync(w, outcome.RunId))!.ToLowerInvariant());
        Assert.Equal(0, outcome.BytesSent);
        Assert.Equal(0, await VersionCountAsync(w));
        Assert.Equal(0, await CountAsync(w, "SELECT count(*) FROM storage.quota_reservations WHERE \"State\" <> 'Released'"));
    }

    // Escenario: fichero que cambia
    [Fact]
    public async Task A_file_that_changes_on_every_upload_is_skipped_as_file_changing_after_3_460_answers()
    {
        await using var w = await StartAsync(seed: dir => Put(dir, "Camera/live.log", "start", 0));
        var writes = 0;
        w.Agent.BeforeUpload = rel =>
        {
            var path = Path.Combine(w.Dir, rel);
            File.WriteAllText(path, $"live-{++writes:D4}");
            File.SetLastWriteTimeUtc(path, Base.AddMinutes(10 + writes));
        };

        var outcome = await w.Agent.RunOnceAsync();

        Assert.Equal(3, outcome.Replans);
        Assert.Equal(1, outcome.Skipped);
        Assert.Equal(RunState.CompletedWithErrors, outcome.Report!.State);
        Assert.Contains(outcome.Report.Issues, i => i.Code == "file_changing" && i.Path == "DCIM/Camera/live.log");
        Assert.Equal(1, outcome.Report.Stats.SkippedChanging);
        Assert.Equal(0, await VersionCountAsync(w));
    }

    // Escenario: permiso denegado
    [Fact]
    public async Task The_Device_session_cannot_create_a_Job_403_session_kind_not_allowed()
    {
        await using var w = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/backup/jobs");
        request.Headers.Authorization = new("Bearer", w.DeviceToken);
        request.Headers.TryAddWithoutValidation(ProtocolHeaders.Protocol, "1");
        request.Content = System.Net.Http.Json.JsonContent.Create(new
        {
            deviceId = w.Device, name = "Otro", targetFolderId = Guid.NewGuid(),
            sources = new[] { new { name = "Otra", clientPath = "/x" } },
            schedule = new { kind = "interval", intervalMinutes = 60, timeZone = "Europe/Madrid", wifiOnly = false, chargingOnly = false },
            deleteMode = "keep",
        });

        using var response = await w.Host.SecureClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("session_kind_not_allowed", (await JsonAsync(response)).GetProperty("code").GetString());
    }
}
